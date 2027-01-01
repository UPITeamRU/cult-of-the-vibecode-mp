namespace COTL_MP_Steam.Session;

internal struct ByeReason(ByeCode code, string detail)
{
	public ByeCode Code = code;

	public string Detail = detail;
}
