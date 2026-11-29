#include "ctmindef.h"
#include "ctdef.h"
#ifndef _REFLECTIVEDLLMAIN_H
#define _REFLECTIVEDLLMAIN_H

/// <summary>
/// The parameter block that has to be written to the target process right after the DLL bytes.
/// It lets the injector select which hook groups are installed instead of always installing all of them.
/// </summary>
typedef struct _CT_LOAD_PARAMS
{
	/// <summary>
	/// CT_LOAD_PARAMS_MAGIC. Guards against callers that pass the DLL buffer directly.
	/// </summary>
	ULONG_PTR Magic;
	/// <summary>
	/// A pointer to the beginning of the DLL file in the target process.
	/// </summary>
	LPBYTE DllBase;
	/// <summary>
	/// The feature mask (CT_FEATURE_*). 0 means CT_FEATURE_ALL.
	/// </summary>
	DWORD FeatureMask;
	/// <summary>
	/// Reserved for future use. Must be 0.
	/// </summary>
	DWORD Reserved;
} CT_LOAD_PARAMS, *PCT_LOAD_PARAMS;

#define CT_LOAD_PARAMS_MAGIC ((ULONG_PTR)0x504C5443) // 'CTLP'

/// <summary>
/// Position independent shellcode that loads the DLL after it was written to the remote process memory.
/// <para>This is the main entry point for reflective DLL injection.</para>
/// </summary>
/// <param name="parameters">A pointer to a CT_LOAD_PARAMS block in the target process.</param>
/// <returns>
/// If this function succeeds, the return value of DllMain;
/// otherwise, FALSE.
/// </returns>
__declspec(dllexport) BOOL WINAPI ReflectiveDllMain(PCT_LOAD_PARAMS parameters);

#endif
