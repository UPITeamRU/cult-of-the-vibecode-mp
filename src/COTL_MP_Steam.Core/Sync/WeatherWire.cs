namespace COTL_MP_Steam.Core.Sync;

/// <summary>
/// Signed wire encoding for WeatherSystemController.WeatherStrength, where Dusting == -1.
/// Casting -1 through unsigned byte previously turned Dusting into 255 on guests.
/// </summary>
public static class WeatherWire
{
    public static byte EncodeStrength(int strength) => unchecked((byte)(sbyte)strength);

    public static sbyte DecodeStrength(byte wire) => unchecked((sbyte)wire);

    public static int PackKey(byte weatherType, sbyte strength) =>
        (weatherType << 8) | unchecked((byte)strength);
}
