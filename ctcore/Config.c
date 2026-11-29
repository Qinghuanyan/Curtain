#include "Config.h"
#include "WindowAffinity.h"
#include "ctwin.h"

static HANDLE ConfigThread;
static PCT_CONFIG Configuration;

VOID InitializeConfig()
{
	// The configuration is read periodically in a background thread.
	ConfigThread = CreateThread(NULL, 0, UpdateConfigThread, NULL, 0, NULL);
}
VOID UninitializeConfig()
{
	TerminateThread(ConfigThread, 0);
	CloseHandle(ConfigThread);
	ConfigThread = NULL;
}
static DWORD WINAPI UpdateConfigThread(LPVOID parameter)
{
	Configuration = LoadCTConfig();

	// Configuration is loaded asynchronously, so the first window enumeration almost always
	// happens before it exists. Re-apply the capture exclusion once the configuration is ready.
	MaintainWindowAffinity();

	while (TRUE)
	{
		// Interval should not be too small, because this thread is running in every injected process.
		Sleep(3000);

		// Re-apply window state every tick so that turning a mode off (hidetaskbar / hidecapture)
		// actually reverts, instead of waiting for some unrelated window enumeration.
		MaintainWindowAffinity();

		PCT_CONFIG newConfiguration = LoadCTConfig();

		if (CompareCTConfig(Configuration, newConfiguration))
		{
			// Configuration hasn't changed.
			DeleteCTConfig(newConfiguration);
		}
		else
		{
			// Store configuration only if it has changed to avoid threading errors.
			PCT_CONFIG oldConfiguration = Configuration;
			Configuration = newConfiguration;
			MaintainWindowAffinity();
			DeleteCTConfig(oldConfiguration);
		}
	}

	return 0;
}

BOOL IsProcessIdHidden(DWORD processId)
{
	return Configuration && IntegerListContains(Configuration->HiddenProcessIds, processId);
}
BOOL IsProcessNameHidden(LPCWSTR name)
{
	return Configuration && StringListContains(Configuration->HiddenProcessNames, name);
}
BOOL HasProcessNameRules()
{
	return Configuration && Configuration->HiddenProcessNames && Configuration->HiddenProcessNames->Count > 0;
}
BOOL IsProcessNameHiddenBuffer(LPCWSTR name, DWORD length)
{
	// No name rules at all: the caller can skip the whole comparison.
	if (!HasProcessNameRules() || !name || length == 0) return FALSE;

	PSTRING_LIST list = Configuration->HiddenProcessNames;
	DWORD nameLength = length / sizeof(WCHAR);

	for (DWORD i = 0; i < list->Count; i++)
	{
		LPCWSTR candidate = list->Values[i];
		if (candidate && (DWORD)lstrlenW(candidate) == nameLength && !_wcsnicmp(candidate, name, (size_t)nameLength))
		{
			return TRUE;
		}
	}

	return FALSE;
}

BOOL IsNameForcedCapture(LPCWSTR name)
{
	return Configuration && StringListContains(Configuration->ForceCaptureNames, name);
}
BOOL HasWindowOverrides()
{
	return Configuration &&
		((Configuration->ForceCaptureNames && Configuration->ForceCaptureNames->Count > 0) ||
		 (Configuration->NoCaptureNames && Configuration->NoCaptureNames->Count > 0));
}
BOOL IsNameForceNoCapture(LPCWSTR name)
{
	return Configuration && StringListContains(Configuration->NoCaptureNames, name);
}
BOOL IsProcessNameHiddenU(UNICODE_STRING name)
{
	PWCHAR chars = ConvertUnicodeStringToString(name);
	if (chars)
	{
		BOOL result = IsProcessNameHidden(chars);
		FREE(chars);
		return result;
	}
	else
	{
		return FALSE;
	}
}
BOOL IsPathHidden(LPCWSTR path)
{
	return Configuration && StringListContains(Configuration->HiddenPaths, path);
}
BOOL IsRegistryPathHidden(LPCWSTR path)
{
	return Configuration && StringListContains(Configuration->HiddenRegistryPaths, path);
}
BOOL IsServiceNameHidden(LPCWSTR name)
{
	return Configuration && StringListContains(Configuration->HiddenServiceNames, name);
}
BOOL IsTcpLocalPortHidden(USHORT port)
{
	return Configuration && IntegerListContains(Configuration->HiddenTcpLocalPorts, port);
}
BOOL IsTcpRemotePortHidden(USHORT port)
{
	return Configuration && IntegerListContains(Configuration->HiddenTcpRemotePorts, port);
}
BOOL IsUdpPortHidden(USHORT port)
{
	return Configuration && IntegerListContains(Configuration->HiddenUdpPorts, port);
}
BOOL IsUserNameHidden(LPCWSTR name)
{
	return Configuration && StringListContains(Configuration->HiddenUserNames, name);
}