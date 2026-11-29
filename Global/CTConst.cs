namespace Global
{
	// These constants must match the preprocessor definitions in ctdef.h
	public static class CTConst
	{
		public const string HidePrefix = "$7c";
		public const ushort CTHeaderOffset = 40;
		public const ushort CTServiceSignature = 0x6373;
		public const ushort CTHelperSignature = 0x6368;
		public const string ControlPipeName = HidePrefix + "control";
	}
}