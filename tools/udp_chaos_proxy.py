#!/usr/bin/env python3
"""
COTL-COOP Layer 2 Local Bidirectional UDP Chaos Proxy (tools/udp_chaos_proxy.py)

Sits between Host and Guest sandbox instances on 127.0.0.1 to inject real wall-clock
RTT, jitter, packet loss, reordering, duplication, and optional rate limiting.

Topology (default ports):
  Host  (binds 127.0.0.1:27770)  <--->  Proxy Host-side  (127.0.0.1:27772)
  Guest (binds 127.0.0.1:27771)  <--->  Proxy Guest-side (127.0.0.1:27773)

Usage:
  python -I tools/udp_chaos_proxy.py --rtt-ms 120 --jitter-ms 25 --loss-pct 5 --reorder-pct 5 --dup-pct 2 --seed 2027
  python -I tools/udp_chaos_proxy.py --self-test
"""

from __future__ import annotations

import argparse
import heapq
import json
import os
import random
import selectors
import signal
import socket
import sys
import threading
import time
from dataclasses import asdict, dataclass
from typing import Dict, List, Optional, Tuple


@dataclass
class ProxyStats:
    host_to_guest_rx: int = 0
    host_to_guest_tx: int = 0
    guest_to_host_rx: int = 0
    guest_to_host_tx: int = 0
    dropped: int = 0
    reordered: int = 0
    duplicated: int = 0
    bytes_rx: int = 0
    bytes_tx: int = 0


class UdpChaosProxy:
    def __init__(
        self,
        *,
        host_peer: Tuple[str, int],
        guest_peer: Tuple[str, int],
        proxy_host_bind: Tuple[str, int],
        proxy_guest_bind: Tuple[str, int],
        rtt_ms: float = 120.0,
        jitter_ms: float = 25.0,
        loss_pct: float = 5.0,
        reorder_pct: float = 5.0,
        reorder_delay_ms: float = 50.0,
        dup_pct: float = 2.0,
        dup_delay_ms: float = 50.0,
        rate_limit_kb: float = 0.0,
        seed: int = 1337,
        learn_peers: bool = True,
    ) -> None:
        self.host_peer: Optional[Tuple[str, int]] = host_peer if host_peer[1] > 0 else None
        self.guest_peer: Optional[Tuple[str, int]] = guest_peer if guest_peer[1] > 0 else None
        self.learn_peers = learn_peers
        self.one_way_ms = max(0.0, rtt_ms / 2.0)
        self.jitter_ms = max(0.0, jitter_ms)
        self.loss_pct = max(0.0, min(100.0, loss_pct))
        self.reorder_pct = max(0.0, min(100.0, reorder_pct))
        self.reorder_delay_ms = max(0.0, reorder_delay_ms)
        self.dup_pct = max(0.0, min(100.0, dup_pct))
        self.dup_delay_ms = max(0.0, dup_delay_ms)
        self.rate_limit_kb = max(0.0, rate_limit_kb)
        self.rng = random.Random(seed)
        self.stats = ProxyStats()

        self.sock_host = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock_host.setblocking(False)
        self.sock_host.bind(proxy_host_bind)

        self.sock_guest = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock_guest.setblocking(False)
        self.sock_guest.bind(proxy_guest_bind)

        self.proxy_host_addr: Tuple[str, int] = self.sock_host.getsockname()
        self.proxy_guest_addr: Tuple[str, int] = self.sock_guest.getsockname()

        self._sel = selectors.DefaultSelector()
        self._sel.register(self.sock_host, selectors.EVENT_READ, data="host")
        self._sel.register(self.sock_guest, selectors.EVENT_READ, data="guest")

        # Min-heap of (deliver_monotonic, seq, direction, payload)
        self._queue: List[Tuple[float, int, str, bytes]] = []
        self._seq = 0
        self._next_tx_slot: Dict[str, float] = {"h2g": 0.0, "g2h": 0.0}
        self._stop = False

    def stop(self) -> None:
        self._stop = True

    def close(self) -> None:
        self._sel.close()
        self.sock_host.close()
        self.sock_guest.close()

    def _roll(self, pct: float) -> bool:
        return pct > 0.0 and (self.rng.random() * 100.0) < pct

    def _delay_seconds(self, direction: str, size: int, now: float) -> float:
        jitter = (self.rng.random() * 2.0 - 1.0) * self.jitter_ms
        prop_s = max(0.0, self.one_way_ms + jitter) / 1000.0
        bw_s = 0.0
        if self.rate_limit_kb > 0.0:
            start = max(now, self._next_tx_slot[direction])
            tx_s = size / (self.rate_limit_kb * 1024.0)
            self._next_tx_slot[direction] = start + tx_s
            bw_s = self._next_tx_slot[direction] - now
        return prop_s + bw_s

    def _schedule(self, direction: str, payload: bytes, now: float) -> None:
        if direction == "h2g":
            self.stats.host_to_guest_rx += 1
        else:
            self.stats.guest_to_host_rx += 1
        self.stats.bytes_rx += len(payload)

        if self._roll(self.loss_pct):
            self.stats.dropped += 1
            return

        deliver_at = now + self._delay_seconds(direction, len(payload), now)
        if self._roll(self.reorder_pct):
            extra_s = (self.reorder_delay_ms * (0.5 + 0.5 * self.rng.random())) / 1000.0
            deliver_at += extra_s
            self.stats.reordered += 1

        self._seq += 1
        heapq.heappush(self._queue, (deliver_at, self._seq, direction, payload))

        if self._roll(self.dup_pct):
            dup_extra_s = (self.dup_delay_ms * self.rng.random()) / 1000.0
            self.stats.duplicated += 1
            self._seq += 1
            heapq.heappush(self._queue, (deliver_at + dup_extra_s, self._seq, direction, payload))

    def _flush_due(self, now: float) -> None:
        while self._queue and self._queue[0][0] <= now:
            _, _, direction, payload = heapq.heappop(self._queue)
            if direction == "h2g":
                if self.guest_peer is None:
                    continue
                try:
                    self.sock_guest.sendto(payload, self.guest_peer)
                    self.stats.host_to_guest_tx += 1
                    self.stats.bytes_tx += len(payload)
                except OSError:
                    pass
            else:
                if self.host_peer is None:
                    continue
                try:
                    self.sock_host.sendto(payload, self.host_peer)
                    self.stats.guest_to_host_tx += 1
                    self.stats.bytes_tx += len(payload)
                except OSError:
                    pass

    def run(self, max_duration_s: Optional[float] = None, stop_file: Optional[str] = None) -> ProxyStats:
        deadline = (time.monotonic() + max_duration_s) if max_duration_s is not None else None
        next_stop_check = 0.0
        while not self._stop:
            now = time.monotonic()
            if stop_file and now >= next_stop_check:
                if os.path.exists(stop_file):
                    break
                next_stop_check = now + 0.2
            if deadline is not None and now >= deadline:
                break
            self._flush_due(now)

            timeout = 0.01
            if self._queue:
                next_due = max(0.0, self._queue[0][0] - time.monotonic())
                timeout = min(timeout, next_due)

            events = self._sel.select(timeout=timeout)
            rx_now = time.monotonic()
            for key, _ in events:
                sock: socket.socket = key.fileobj  # type: ignore[assignment]
                side: str = key.data
                while True:
                    try:
                        data, addr = sock.recvfrom(65535)
                    except BlockingIOError:
                        break
                    except OSError:
                        break
                    if side == "host":
                        if self.learn_peers and self.host_peer is None:
                            self.host_peer = addr
                        self._schedule("h2g", data, rx_now)
                    else:
                        if self.learn_peers and self.guest_peer is None:
                            self.guest_peer = addr
                        self._schedule("g2h", data, rx_now)

            self._flush_due(time.monotonic())
        return self.stats


def run_self_test() -> int:
    # Test 1: Clean bidirectional forwarding with 24ms RTT (12ms one-way)
    host_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    guest_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    host_sock.bind(("127.0.0.1", 0))
    guest_sock.bind(("127.0.0.1", 0))
    host_sock.settimeout(1.0)
    guest_sock.settimeout(1.0)

    proxy1 = UdpChaosProxy(
        host_peer=host_sock.getsockname(),
        guest_peer=guest_sock.getsockname(),
        proxy_host_bind=("127.0.0.1", 0),
        proxy_guest_bind=("127.0.0.1", 0),
        rtt_ms=24.0,
        jitter_ms=0.0,
        loss_pct=0.0,
        reorder_pct=0.0,
        dup_pct=0.0,
        seed=42,
    )
    t1 = threading.Thread(target=proxy1.run, daemon=True)
    t1.start()
    try:
        t0 = time.monotonic()
        for i in range(10):
            host_sock.sendto(f"h2g:{i}".encode("ascii"), proxy1.proxy_host_addr)
            guest_sock.sendto(f"g2h:{i}".encode("ascii"), proxy1.proxy_guest_addr)
        got_guest = [guest_sock.recvfrom(1024)[0].decode("ascii") for _ in range(10)]
        got_host = [host_sock.recvfrom(1024)[0].decode("ascii") for _ in range(10)]
        elapsed_ms = (time.monotonic() - t0) * 1000.0
        assert got_guest == [f"h2g:{i}" for i in range(10)], f"Unexpected guest packets: {got_guest}"
        assert got_host == [f"g2h:{i}" for i in range(10)], f"Unexpected host packets: {got_host}"
        assert elapsed_ms >= 8.0, f"Expected >=8ms simulated propagation delay, got {elapsed_ms:.2f}ms"
        assert proxy1.stats.dropped == 0 and proxy1.stats.duplicated == 0
    finally:
        proxy1.stop()
        t1.join(timeout=1.0)
        proxy1.close()

    # Test 2: Chaos profile (RTT + jitter + loss + reorder + dup)
    proxy2 = UdpChaosProxy(
        host_peer=host_sock.getsockname(),
        guest_peer=guest_sock.getsockname(),
        proxy_host_bind=("127.0.0.1", 0),
        proxy_guest_bind=("127.0.0.1", 0),
        rtt_ms=40.0,
        jitter_ms=10.0,
        loss_pct=15.0,
        reorder_pct=30.0,
        reorder_delay_ms=40.0,
        dup_pct=20.0,
        dup_delay_ms=25.0,
        seed=2027,
    )
    t2 = threading.Thread(target=proxy2.run, daemon=True)
    t2.start()
    received_seqs: List[int] = []
    try:
        for i in range(80):
            host_sock.sendto(f"pkt:{i}".encode("ascii"), proxy2.proxy_host_addr)
            time.sleep(0.002)
        guest_sock.settimeout(0.25)
        while True:
            try:
                data, _ = guest_sock.recvfrom(1024)
            except socket.timeout:
                break
            text = data.decode("ascii")
            assert text.startswith("pkt:"), f"Corrupted payload: {text!r}"
            received_seqs.append(int(text.split(":", 1)[1]))

        assert len(received_seqs) > 20, f"Too few packets arrived: {len(received_seqs)}"
        assert proxy2.stats.dropped > 0, "Expected drops under 15% loss"
        assert proxy2.stats.reordered > 0, "Expected reorders under 30% reorder"
        assert proxy2.stats.duplicated > 0, "Expected duplicates under 20% dup"
        has_out_of_order = any(received_seqs[i] < received_seqs[i - 1] for i in range(1, len(received_seqs)))
        assert has_out_of_order, "Expected observable out-of-order delivery"
    finally:
        proxy2.stop()
        t2.join(timeout=1.0)
        proxy2.close()
        host_sock.close()
        guest_sock.close()

    print(
        "ALL OK (2/2 udp_chaos_proxy self-tests passed: "
        f"rx={proxy2.stats.host_to_guest_rx}, tx={proxy2.stats.host_to_guest_tx}, "
        f"dropped={proxy2.stats.dropped}, reordered={proxy2.stats.reordered}, dup={proxy2.stats.duplicated})"
    )
    return 0


def main(argv: List[str]) -> int:
    parser = argparse.ArgumentParser(description="COTL-COOP Bidirectional Local UDP Chaos Proxy")
    parser.add_argument("--host-ip", default="127.0.0.1")
    parser.add_argument("--host-port", type=int, default=27770, help="Host LocalUdpTransport bind port")
    parser.add_argument("--guest-ip", default="127.0.0.1")
    parser.add_argument("--guest-port", type=int, default=27771, help="Guest LocalUdpTransport bind port")
    parser.add_argument("--proxy-host-port", type=int, default=27772, help="Port Host sends to")
    parser.add_argument("--proxy-guest-port", type=int, default=27773, help="Port Guest sends to")
    parser.add_argument("--rtt-ms", type=float, default=120.0)
    parser.add_argument("--jitter-ms", type=float, default=25.0)
    parser.add_argument("--loss-pct", type=float, default=5.0)
    parser.add_argument("--reorder-pct", type=float, default=5.0)
    parser.add_argument("--reorder-delay-ms", type=float, default=50.0)
    parser.add_argument("--dup-pct", type=float, default=2.0)
    parser.add_argument("--dup-delay-ms", type=float, default=50.0)
    parser.add_argument("--rate-limit-kb", type=float, default=0.0)
    parser.add_argument("--seed", type=int, default=2027)
    parser.add_argument("--duration", type=float, default=None, help="Optional auto-exit duration in seconds")
    parser.add_argument("--stats-file", default=None, help="Optional JSON stats path written on exit")
    parser.add_argument("--stop-file", default=None, help="Finish and save stats when this file appears")
    parser.add_argument("--self-test", action="store_true", help="Run built-in loopback verification")
    args = parser.parse_args(argv)

    if args.self_test:
        return run_self_test()

    proxy = UdpChaosProxy(
        host_peer=(args.host_ip, args.host_port),
        guest_peer=(args.guest_ip, args.guest_port),
        proxy_host_bind=("127.0.0.1", args.proxy_host_port),
        proxy_guest_bind=("127.0.0.1", args.proxy_guest_port),
        rtt_ms=args.rtt_ms,
        jitter_ms=args.jitter_ms,
        loss_pct=args.loss_pct,
        reorder_pct=args.reorder_pct,
        reorder_delay_ms=args.reorder_delay_ms,
        dup_pct=args.dup_pct,
        dup_delay_ms=args.dup_delay_ms,
        rate_limit_kb=args.rate_limit_kb,
        seed=args.seed,
    )

    def _handle_sig(_signum: int, _frame: object) -> None:
        proxy.stop()

    signal.signal(signal.SIGINT, _handle_sig)
    if hasattr(signal, "SIGTERM"):
        signal.signal(signal.SIGTERM, _handle_sig)

    print(
        f"[udp_chaos_proxy] listening host_side={proxy.proxy_host_addr} -> guest={args.guest_ip}:{args.guest_port} | "
        f"guest_side={proxy.proxy_guest_addr} -> host={args.host_ip}:{args.host_port} | "
        f"rtt={args.rtt_ms}ms jitter=+/-{args.jitter_ms}ms loss={args.loss_pct}% reorder={args.reorder_pct}% dup={args.dup_pct}% seed={args.seed}",
        flush=True,
    )
    try:
        stats = proxy.run(max_duration_s=args.duration, stop_file=args.stop_file)
    finally:
        proxy.close()

    if args.stats_file:
        with open(args.stats_file, "w", encoding="utf-8") as f:
            json.dump(asdict(stats), f, indent=2)

    print(f"[udp_chaos_proxy] stopped: {json.dumps(asdict(stats))}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
