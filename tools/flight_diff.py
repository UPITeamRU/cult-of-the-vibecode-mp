#!/usr/bin/env python3
"""
COTL-COOP Layer 2 Flight Recorder Diff & Trace Shrinker (tools/flight_diff.py)

Compares host and guest JSON-lines flight traces (schema in docs/test-plan.md Section 4.1),
identifies the exact first divergence frame across all co-op invariants, and optionally emits
a minimized causal regression fixture JSON for Layer 1 replay.

Usage:
  python -I tools/flight_diff.py <host.jsonl> <guest.jsonl> [--out-fixture <path.json>] [--json]
  python -I tools/flight_diff.py --self-test
"""

from __future__ import annotations

import argparse
import bisect
import json
import math
import os
import sys
import tempfile
from dataclasses import asdict, dataclass
from typing import Any, Dict, List, Optional, Tuple


@dataclass
class Divergence:
    kind: str
    t_host: Optional[float]
    t_guest: Optional[float]
    seq_host: Optional[int]
    seq_guest: Optional[int]
    epoch: Optional[int]
    room: Optional[Tuple[int, int]]
    scene: Optional[str]
    summary: str
    detail: Dict[str, Any]


def load_jsonl(path: str) -> List[Dict[str, Any]]:
    records: List[Dict[str, Any]] = []
    with open(path, "r", encoding="utf-8-sig") as f:
        for line_no, raw in enumerate(f, start=1):
            line = raw.strip()
            if not line:
                continue
            try:
                obj = json.loads(line)
            except json.JSONDecodeError as exc:
                raise ValueError(f"{path}:{line_no}: invalid JSON: {exc}") from exc
            if isinstance(obj, dict):
                records.append(obj)
    records.sort(key=lambda r: (float(r.get("t", 0.0)), int(r.get("seq", 0))))
    return records


def estimate_clock_offset(host: List[Dict[str, Any]], guest: List[Dict[str, Any]]) -> float:
    """
    Estimate (t_guest - t_host) in seconds from the shared loopback clock when
    available. For separate machines and older traces use paired transition events
    (room_change_sent/recv or base_door_sent/recv keyed by epoch), falling back to
    the first shared-epoch frame or initial timestamp difference.
    """
    def origin(frames):
        samples = sorted(float(r["t"]) - r["loopback_utc"] for r in frames
                         if r.get("loopback_utc") is not None)
        return samples[len(samples) // 2] if samples else None

    host_origin, guest_origin = origin(host), origin(guest)
    if host_origin is not None and guest_origin is not None:
        return guest_origin - host_origin

    sent_by_epoch: Dict[int, float] = {}
    for rec in host:
        ev = rec.get("ev")
        ep = rec.get("epoch")
        if ev in ("room_change_sent", "base_door_sent") and ep is not None:
            sent_by_epoch.setdefault(int(ep), float(rec["t"]))

    offsets: List[float] = []
    for rec in guest:
        ev = rec.get("ev")
        ep = rec.get("epoch")
        if ev in ("room_change_recv", "base_door_recv") and ep is not None and int(ep) in sent_by_epoch:
            rtt_sec = max(0.0, float(rec.get("rtt", 0.0))) / 1000.0
            offsets.append(float(rec["t"]) - (sent_by_epoch[int(ep)] + 0.5 * rtt_sec))

    if offsets:
        offsets.sort()
        return offsets[len(offsets) // 2]

    if host and guest:
        return float(guest[0].get("t", 0.0)) - float(host[0].get("t", 0.0))
    return 0.0


def _dist2d(a: Optional[List[float]], b: Optional[List[float]]) -> float:
    if not a or not b or len(a) < 2 or len(b) < 2:
        return 0.0
    dx = float(a[0]) - float(b[0])
    dy = float(a[1]) - float(b[1])
    return math.hypot(dx, dy)


def _nearest_host_frame(
    host: List[Dict[str, Any]], host_times: List[float], target_t: float
) -> Optional[Dict[str, Any]]:
    if not host:
        return None
    idx = bisect.bisect_left(host_times, target_t)
    if idx == 0:
        return host[0]
    if idx >= len(host):
        return host[-1]
    before = host[idx - 1]
    after = host[idx]
    if abs(float(before["t"]) - target_t) <= abs(float(after["t"]) - target_t):
        return before
    return after


def analyze_traces(
    host: List[Dict[str, Any]],
    guest: List[Dict[str, Any]],
    *,
    pos_tol: float = 0.75,
    pos_sustained_s: float = 0.30,
    room_grace_s: float = 1.50,
    ping_pong_window_s: float = 1.50,
    boss_grace_s: float = 1.00,
    revive_window_s: float = 2.00,
    pending_rel_cap: int = 524288,
    pending_rel_sustained_s: float = 1.00,
) -> Dict[str, Any]:
    offset = estimate_clock_offset(host, guest)
    host_times = [float(r.get("t", 0.0)) for r in host]
    divergences: List[Divergence] = []

    # 1. OOB spawns / out-of-bounds checks on either peer
    for role_name, stream in (("host", host), ("guest", guest)):
        for r in stream:
            if r.get("in_bounds") is False or r.get("ev") == "oob_detected":
                t_val = float(r.get("t", 0.0))
                divergences.append(
                    Divergence(
                        kind="OOB_SPAWN",
                        t_host=t_val if role_name == "host" else round(t_val - offset, 4),
                        t_guest=t_val if role_name == "guest" else round(t_val + offset, 4),
                        seq_host=r.get("seq") if role_name == "host" else None,
                        seq_guest=r.get("seq") if role_name == "guest" else None,
                        epoch=r.get("epoch"),
                        room=(r.get("rx", 0), r.get("ry", 0)),
                        scene=r.get("scene"),
                        summary=f"{role_name} out of room bounds at {r.get('lpos')} (bounds={r.get('bounds')})",
                        detail={"role": role_name, "lpos": r.get("lpos"), "bounds": r.get("bounds"), "ev": r.get("ev")},
                    )
                )
                break

    # 2. Room ping-pong on guest (A -> B -> A within ping_pong_window_s)
    room_history: List[Tuple[float, Tuple[int, int], Optional[int], Optional[int], Optional[str]]] = []
    for r in guest:
        if "rx" not in r or "ry" not in r:
            continue
        cur = (int(r["rx"]), int(r["ry"]))
        t_g = float(r.get("t", 0.0))
        if not room_history or room_history[-1][1] != cur:
            room_history.append((t_g, cur, r.get("seq"), r.get("epoch"), r.get("scene")))
            if len(room_history) >= 3:
                t_a, room_a, _, _, _ = room_history[-3]
                t_b, room_b, _, _, _ = room_history[-2]
                t_c, room_c, seq_c, ep_c, sc_c = room_history[-1]
                if room_a == room_c and room_a != room_b and (t_c - t_a) <= ping_pong_window_s:
                    divergences.append(
                        Divergence(
                            kind="ROOM_PING_PONG",
                            t_host=round(t_c - offset, 4),
                            t_guest=t_c,
                            seq_host=None,
                            seq_guest=seq_c,
                            epoch=ep_c,
                            room=room_c,
                            scene=sc_c,
                            summary=f"guest room ping-pong {room_a} -> {room_b} -> {room_c} in {t_c - t_a:.3f}s",
                            detail={"rooms": [room_a, room_b, room_c], "span_s": round(t_c - t_a, 4)},
                        )
                    )
                    break

    # 3. Revive spam on guest (>1 revive_recv for same slot within revive_window_s, or non-increasing rev_gen)
    revive_times_by_slot: Dict[int, List[Tuple[float, Optional[int], Optional[int]]]] = {}
    for r in guest:
        if r.get("ev") != "revive_recv":
            continue
        t_g = float(r.get("t", 0.0))
        detail = r.get("detail") or {}
        slot = int(detail.get("slot", 1))
        gen = detail.get("gen")
        history = revive_times_by_slot.setdefault(slot, [])
        dup_gen = gen is not None and any(prev_gen is not None and int(gen) <= int(prev_gen) for _, prev_gen, _ in history)
        burst = any((t_g - prev_t) <= revive_window_s for prev_t, _, _ in history)
        if dup_gen or burst:
            divergences.append(
                Divergence(
                    kind="REVIVE_SPAM",
                    t_host=round(t_g - offset, 4),
                    t_guest=t_g,
                    seq_host=None,
                    seq_guest=r.get("seq"),
                    epoch=r.get("epoch"),
                    room=(r.get("rx", 0), r.get("ry", 0)),
                    scene=r.get("scene"),
                    summary=f"guest slot {slot} duplicate/burst revive_recv (gen={gen}, dup_gen={dup_gen}, burst={burst})",
                    detail={"slot": slot, "gen": gen, "dup_gen": dup_gen, "burst": burst},
                )
            )
            break
        history.append((t_g, gen, r.get("seq")))

    # 4-7. Time-aligned cross-peer checks (room mismatch, puppet divergence, hidden boss/orphan, send-buffer saturation)
    room_mismatch_since: Optional[float] = None
    puppet_err_since: Optional[float] = None
    boss_miss_since: Optional[float] = None
    buf_sat_since: Optional[float] = None

    found_kinds = {d.kind for d in divergences}
    # Connection precedes the save handoff. Only the initial menu / loading
    # interval is exempt. Any later loss of the shared world is still checked.
    joined = False
    comparable_frames = 0

    for g in guest:
        t_g = float(g.get("t", 0.0))
        t_h_est = t_g - offset
        h = _nearest_host_frame(host, host_times, t_h_est)
        if h is None:
            continue
        if not joined:
            joined = all(
                frame.get("connected", True) and frame.get("playable", True)
                and frame.get("coop", True) and frame.get("players", 2) == 2
                and frame.get("trans", "idle") == "idle"
                for frame in (h, g)
            )
            if not joined:
                continue
        comparable_frames += 1

        # 4. Sustained room/location mismatch
        same_scene = g.get("scene") == h.get("scene")
        same_loc = g.get("loc") == h.get("loc")
        same_room = (g.get("rx"), g.get("ry")) == (h.get("rx"), h.get("ry"))
        same_epoch = g.get("epoch") == h.get("epoch")
        if "ROOM_DESYNC" not in found_kinds:
            if not (same_scene and same_loc and same_room and same_epoch):
                if room_mismatch_since is None:
                    room_mismatch_since = t_g
                elif (t_g - room_mismatch_since) >= room_grace_s:
                    divergences.append(
                        Divergence(
                            kind="ROOM_DESYNC",
                            t_host=float(h.get("t", 0.0)),
                            t_guest=t_g,
                            seq_host=h.get("seq"),
                            seq_guest=g.get("seq"),
                            epoch=g.get("epoch"),
                            room=(g.get("rx", 0), g.get("ry", 0)),
                            scene=g.get("scene"),
                            summary=(
                                f"room/location desync for {t_g - room_mismatch_since:.2f}s: "
                                f"host=({h.get('scene')},{h.get('loc')},{h.get('rx')},{h.get('ry')}) vs "
                                f"guest=({g.get('scene')},{g.get('loc')},{g.get('rx')},{g.get('ry')})"
                            ),
                            detail={
                                "host_room": [h.get("scene"), h.get("loc"), h.get("rx"), h.get("ry")],
                                "guest_room": [g.get("scene"), g.get("loc"), g.get("rx"), g.get("ry")],
                                "duration_s": round(t_g - room_mismatch_since, 4),
                            },
                        )
                    )
                    found_kinds.add("ROOM_DESYNC")
            else:
                room_mismatch_since = None

        # 5. Steady-state puppet position divergence (when both in same room/epoch and not transitioning)
        idle_trans = g.get("trans", "idle") == "idle" and h.get("trans", "idle") == "idle"
        if "PUPPET_DIVERGENCE" not in found_kinds:
            if same_scene and same_loc and same_room and same_epoch and idle_trans:
                err_host_on_guest = _dist2d(h.get("lpos"), g.get("rpos"))
                err_guest_on_host = _dist2d(g.get("lpos"), h.get("rpos"))
                max_err = max(err_host_on_guest, err_guest_on_host)
                if max_err > pos_tol:
                    if puppet_err_since is None:
                        puppet_err_since = t_g
                    elif (t_g - puppet_err_since) >= pos_sustained_s:
                        divergences.append(
                            Divergence(
                                kind="PUPPET_DIVERGENCE",
                                t_host=float(h.get("t", 0.0)),
                                t_guest=t_g,
                                seq_host=h.get("seq"),
                                seq_guest=g.get("seq"),
                                epoch=g.get("epoch"),
                                room=(g.get("rx", 0), g.get("ry", 0)),
                                scene=g.get("scene"),
                                summary=f"sustained puppet divergence {max_err:.2f}u > {pos_tol:.2f}u for {t_g - puppet_err_since:.2f}s",
                                detail={
                                    "err_host_on_guest": round(err_host_on_guest, 4),
                                    "err_guest_on_host": round(err_guest_on_host, 4),
                                    "host_lpos": h.get("lpos"),
                                    "guest_rpos": g.get("rpos"),
                                    "guest_lpos": g.get("lpos"),
                                    "host_rpos": h.get("rpos"),
                                },
                            )
                        )
                        found_kinds.add("PUPPET_DIVERGENCE")
                else:
                    puppet_err_since = None
            else:
                puppet_err_since = None

        # 6. Hidden active boss / orphaned enemies on guest
        if "HIDDEN_BOSS_OR_ORPHAN" not in found_kinds:
            boss_missing = (
                same_scene
                and same_room
                and same_epoch
                and int(h.get("bosses", 0)) > 0
                and int(g.get("bosses", 0)) == 0
            )
            orphans_present = int(g.get("orphans", 0)) > 0
            if boss_missing or orphans_present:
                if boss_miss_since is None:
                    boss_miss_since = t_g
                elif (t_g - boss_miss_since) >= boss_grace_s:
                    divergences.append(
                        Divergence(
                            kind="HIDDEN_BOSS_OR_ORPHAN",
                            t_host=float(h.get("t", 0.0)),
                            t_guest=t_g,
                            seq_host=h.get("seq"),
                            seq_guest=g.get("seq"),
                            epoch=g.get("epoch"),
                            room=(g.get("rx", 0), g.get("ry", 0)),
                            scene=g.get("scene"),
                            summary=(
                                f"boss/orphan desync for {t_g - boss_miss_since:.2f}s: "
                                f"host_bosses={h.get('bosses', 0)}, guest_bosses={g.get('bosses', 0)}, guest_orphans={g.get('orphans', 0)}"
                            ),
                            detail={
                                "host_bosses": h.get("bosses", 0),
                                "guest_bosses": g.get("bosses", 0),
                                "guest_orphans": g.get("orphans", 0),
                            },
                        )
                    )
                    found_kinds.add("HIDDEN_BOSS_OR_ORPHAN")
            else:
                boss_miss_since = None

        # 7. Sustained reliable send-buffer saturation
        if "SEND_BUFFER_SATURATION" not in found_kinds:
            sat = max(int(h.get("pending_rel", 0)), int(g.get("pending_rel", 0))) > pending_rel_cap
            if sat:
                if buf_sat_since is None:
                    buf_sat_since = t_g
                elif (t_g - buf_sat_since) >= pending_rel_sustained_s:
                    divergences.append(
                        Divergence(
                            kind="SEND_BUFFER_SATURATION",
                            t_host=float(h.get("t", 0.0)),
                            t_guest=t_g,
                            seq_host=h.get("seq"),
                            seq_guest=g.get("seq"),
                            epoch=g.get("epoch"),
                            room=(g.get("rx", 0), g.get("ry", 0)),
                            scene=g.get("scene"),
                            summary=f"reliable send buffer > {pending_rel_cap} B for {t_g - buf_sat_since:.2f}s",
                            detail={
                                "host_pending_rel": h.get("pending_rel", 0),
                                "guest_pending_rel": g.get("pending_rel", 0),
                            },
                        )
                    )
                    found_kinds.add("SEND_BUFFER_SATURATION")
            else:
                buf_sat_since = None

    if not joined:
        divergences.append(Divergence(
            "NO_SHARED_PLAY", None, None, None, None, None, None, None,
            "No shared playable co-op frames after the save handoff", {}
        ))
    divergences.sort(key=lambda d: (d.t_guest if d.t_guest is not None else float("inf"), d.kind))
    first = divergences[0] if divergences else None
    return {
        "status": "PASS" if first is None else "FAIL",
        "clock_offset_guest_minus_host_s": round(offset, 4),
        "host_frames": len(host),
        "guest_frames": len(guest),
        "compared_frames": comparable_frames,
        "divergence_count": len(divergences),
        "first_divergence": asdict(first) if first else None,
        "divergences": [asdict(d) for d in divergences],
    }


def shrink_to_fixture(
    host: List[Dict[str, Any]],
    guest: List[Dict[str, Any]],
    report: Dict[str, Any],
    pre_window_s: float = 2.0,
    post_window_s: float = 0.5,
) -> Dict[str, Any]:
    """
    Shrink host & guest traces around the first divergence to a minimal causal regression
    fixture (preserving all event frames + boundary periodic snapshots in the window).
    """
    first = report.get("first_divergence")
    if not first:
        return {"status": "NO_DIVERGENCE", "host_slice": [], "guest_slice": []}

    t_h = first["t_host"] if first["t_host"] is not None else 0.0
    t_g = first["t_guest"] if first["t_guest"] is not None else 0.0

    def slice_stream(stream: List[Dict[str, Any]], center_t: float) -> List[Dict[str, Any]]:
        lo = center_t - pre_window_s
        hi = center_t + post_window_s
        in_win = [r for r in stream if lo <= float(r.get("t", 0.0)) <= hi]
        if len(in_win) <= 6:
            return in_win
        kept: List[Dict[str, Any]] = []
        for idx, r in enumerate(in_win):
            is_boundary = idx in (0, len(in_win) - 1)
            is_event = bool(r.get("ev"))
            is_bad = r.get("in_bounds") is False or int(r.get("orphans", 0)) > 0
            near_center = abs(float(r.get("t", 0.0)) - center_t) <= 0.25
            if is_boundary or is_event or is_bad or near_center:
                kept.append(r)
        return kept

    host_slice = slice_stream(host, t_h)
    guest_slice = slice_stream(guest, t_g)
    return {
        "schema_version": 1,
        "first_divergence": first,
        "clock_offset_guest_minus_host_s": report["clock_offset_guest_minus_host_s"],
        "original_counts": {"host": len(host), "guest": len(guest)},
        "shrunk_counts": {"host": len(host_slice), "guest": len(guest_slice)},
        "host_slice": host_slice,
        "guest_slice": guest_slice,
    }


def _make_frame(role: str, seq: int, t: float, **overrides: Any) -> Dict[str, Any]:
    base: Dict[str, Any] = {
        "v": 1,
        "seq": seq,
        "t": round(t, 4),
        "role": role,
        "scene": "Dungeon1",
        "loc": "Dungeon1_1",
        "rx": 0,
        "ry": 1,
        "epoch": 1,
        "trans": "idle",
        "lpos": [0.0, 0.0, 0.0],
        "rpos": [0.0, 0.0, 0.0],
        "bounds": [-7.5, -5.0, 7.5, 5.0],
        "in_bounds": True,
        "bosses": 0,
        "orphans": 0,
        "rtt": 100,
        "pending_rel": 0,
    }
    base.update(overrides)
    return base


def run_self_test() -> int:
    # Case 1: Clean aligned session with 12.5s clock skew between host and guest clocks -> PASS
    skew = 12.5
    host_clean = [
        _make_frame("host", i, i * 0.1, lpos=[i * 0.1, 0.0, 0.0], rpos=[i * 0.1 - 0.5, 0.0, 0.0])
        for i in range(1, 51)
    ]
    guest_clean = [
        _make_frame("guest", i, skew + i * 0.1, lpos=[i * 0.1 - 0.5, 0.0, 0.0], rpos=[i * 0.1, 0.0, 0.0])
        for i in range(1, 51)
    ]
    host_clean[5]["ev"] = "room_change_sent"
    host_clean[5]["epoch"] = 2
    guest_clean[5]["ev"] = "room_change_recv"
    guest_clean[5]["epoch"] = 2
    for i in range(6, 50):
        host_clean[i]["epoch"] = 2
        guest_clean[i]["epoch"] = 2

    res_clean = analyze_traces(host_clean, guest_clean)
    assert res_clean["status"] == "PASS", f"Expected PASS on clean trace, got {res_clean}"

    # Case 2: OOB Spawn detected & shrunk
    guest_oob = [dict(r) for r in guest_clean]
    guest_oob[30]["in_bounds"] = False
    guest_oob[30]["lpos"] = [14.2, -9.8, 0.0]
    guest_oob[30]["ev"] = "room_placed"
    res_oob = analyze_traces(host_clean, guest_oob)
    assert res_oob["status"] == "FAIL" and res_oob["first_divergence"]["kind"] == "OOB_SPAWN", res_oob
    fixture = shrink_to_fixture(host_clean, guest_oob, res_oob)
    assert fixture["shrunk_counts"]["guest"] < len(guest_oob), "Expected shrinker to reduce frame count"

    # Case 3: Room Ping-Pong (0,1 -> 0,2 -> 0,1 within 1.5s)
    guest_pp = [dict(r) for r in guest_clean]
    guest_pp[10]["ry"] = 2
    guest_pp[12]["ry"] = 1
    res_pp = analyze_traces(host_clean, guest_pp)
    assert res_pp["status"] == "FAIL" and res_pp["first_divergence"]["kind"] == "ROOM_PING_PONG", res_pp

    # Case 4: Sustained Puppet Divergence (> 0.75u for >= 0.30s)
    guest_div = [dict(r) for r in guest_clean]
    for i in range(20, 26):
        guest_div[i]["rpos"] = [9.0, 9.0, 0.0]
    res_div = analyze_traces(host_clean, guest_div)
    assert res_div["status"] == "FAIL" and res_div["first_divergence"]["kind"] == "PUPPET_DIVERGENCE", res_div

    # Case 5: Hidden Boss / Orphan
    host_boss = [dict(r, bosses=1) for r in host_clean]
    guest_boss = [dict(r, bosses=0, orphans=1) for r in guest_clean]
    res_boss = analyze_traces(host_boss, guest_boss)
    assert res_boss["status"] == "FAIL" and res_boss["first_divergence"]["kind"] == "HIDDEN_BOSS_OR_ORPHAN", res_boss

    # Case 6: Revive Spam
    guest_rev = [dict(r) for r in guest_clean]
    guest_rev[15]["ev"] = "revive_recv"
    guest_rev[15]["detail"] = {"slot": 1, "gen": 1}
    guest_rev[18]["ev"] = "revive_recv"
    guest_rev[18]["detail"] = {"slot": 1, "gen": 1}
    res_rev = analyze_traces(host_clean, guest_rev)
    assert res_rev["status"] == "FAIL" and res_rev["first_divergence"]["kind"] == "REVIVE_SPAM", res_rev

    # Case 7: Send buffer saturation + JSONL file round-trip
    with tempfile.TemporaryDirectory() as tmp:
        hp = os.path.join(tmp, "host.jsonl")
        gp = os.path.join(tmp, "guest.jsonl")
        host_sat = [dict(r, pending_rel=900000) if i >= 20 else dict(r) for i, r in enumerate(host_clean)]
        with open(hp, "w", encoding="utf-8") as f:
            for r in host_sat:
                f.write(json.dumps(r) + "\n")
        with open(gp, "w", encoding="utf-8") as f:
            for r in guest_clean:
                f.write(json.dumps(r) + "\n")
        res_sat = analyze_traces(load_jsonl(hp), load_jsonl(gp))
        assert res_sat["status"] == "FAIL" and res_sat["first_divergence"]["kind"] == "SEND_BUFFER_SATURATION", res_sat

    loading = [dict(r, scene="Main Menu", playable=False, players=0) for r in guest_clean]
    assert analyze_traces(host_clean, loading[:25] + guest_clean[25:])["status"] == "PASS"
    assert analyze_traces(host_clean, loading)["first_divergence"]["kind"] == "NO_SHARED_PLAY"
    assert analyze_traces([], [])["status"] == "FAIL"
    assert analyze_traces(host_clean, guest_clean[:10] + loading[10:])["status"] == "FAIL"
    assert analyze_traces(host_clean, [dict(r, epoch=3) for r in guest_clean])["status"] == "FAIL"
    # A slow fade delivers the event late. Local time alignment must ignore that delay.
    tx = [dict(t=3, loopback_utc=104, ev="room_change_sent", epoch=2)]
    rx = [dict(t=2, loopback_utc=105, ev="room_change_recv", epoch=2)]
    assert estimate_clock_offset(tx, rx) == -2.0
    print("ALL OK (13/13 flight_diff self-tests passed)")
    return 0


def main(argv: List[str]) -> int:
    parser = argparse.ArgumentParser(description="COTL-COOP Flight Recorder Diff & Shrinker")
    parser.add_argument("host", nargs="?", help="Host JSONL flight trace path")
    parser.add_argument("guest", nargs="?", help="Guest JSONL flight trace path")
    parser.add_argument("--out-fixture", help="Write shrunk regression fixture JSON to this path")
    parser.add_argument("--json", action="store_true", help="Emit full JSON report to stdout")
    parser.add_argument("--pos-tol", type=float, default=0.75)
    parser.add_argument("--room-grace", type=float, default=1.50)
    parser.add_argument("--boss-grace", type=float, default=1.00)
    parser.add_argument("--self-test", action="store_true", help="Run built-in verification suite")
    args = parser.parse_args(argv)

    if args.self_test:
        return run_self_test()

    if not args.host or not args.guest:
        parser.error("Provide <host.jsonl> <guest.jsonl> or --self-test")

    host_trace = load_jsonl(args.host)
    guest_trace = load_jsonl(args.guest)
    report = analyze_traces(
        host_trace,
        guest_trace,
        pos_tol=args.pos_tol,
        room_grace_s=args.room_grace,
        boss_grace_s=args.boss_grace,
    )

    if args.out_fixture and report["first_divergence"]:
        fixture = shrink_to_fixture(host_trace, guest_trace, report)
        with open(args.out_fixture, "w", encoding="utf-8") as f:
            json.dump(fixture, f, indent=2)

    if args.json:
        print(json.dumps(report, indent=2))
    else:
        print(
            f"RESULT: {report['status']} | frames host={report['host_frames']} guest={report['guest_frames']} "
            f"| compared={report['compared_frames']} | offset={report['clock_offset_guest_minus_host_s']}s | divergences={report['divergence_count']}"
        )
        if report["first_divergence"]:
            fd = report["first_divergence"]
            print(
                f"FIRST DIVERGENCE [{fd['kind']}] at t_guest={fd['t_guest']}s (epoch={fd['epoch']}, room={fd['room']}): "
                f"{fd['summary']}"
            )
    return 0 if report["status"] == "PASS" else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
