#define CUSTOM_ENTRY
#include "ctwin.h"
#include "ctprocess.h"

// Uninstall64.exe is extracted and executed by Uninstall.exe

int main()
{
	EnabledDebugPrivilege();

	// Detach ct service from its host process.
	DetachCTService();

	// Detach all injected processes.
	DetachAllInjectedProcesses();

	return 0;
}