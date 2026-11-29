#include "ctmindef.h"
#ifndef _CTPROCESS_H
#define _CTPROCESS_H

/// <summary>
/// Defines the ct header.
/// </summary>
typedef struct _CT_PROCESS
{
	/// <summary>
	/// The process ID of the process.
	/// </summary>
	DWORD ProcessId;
	/// <summary>
	/// The signature (CT_SIGNATURE, CT_SERVICE_SIGNATURE, or CT_HELPER_SIGNATURE).
	/// </summary>
	WORD Signature;
	/// <summary>
	/// A function pointer that can be invoked remotely using NtCreateThreadEx to gracefully detach the injected library.
	/// </summary>
	DWORD64 DetachAddress;
} CT_PROCESS, *PCT_PROCESS;

/// <summary>
/// Injects a DLL using reflective DLL injection.
/// <para>The DLL must export a function called "ReflectiveDllMain".</para>
/// <para>The bitness of the target process must match that of the DLL file.</para>
/// <para>The integrity level of the target process must be at least medium.</para>
/// <para>The process must not be critical.</para>
/// </summary>
/// <param name="processId">The process to inject the DLL in.</param>
/// <param name="dll">A buffer with the DLL file.</param>
/// <param name="dllSize">dllSize The size of the DLL file.</param>
/// <param name="timeout">The number of milliseconds to wait for the DllMain method to return.</param>
/// <returns>
/// TRUE, if the DLL was successfully injected and DllMain returned TRUE;
/// otherwise, FALSE.
/// If the timeout was exceeded, this function returns FALSE.
/// </returns>
BOOL InjectDllReflective(DWORD processId, LPBYTE dll, DWORD dllSize, DWORD timeout);
/// <summary>
/// Injects all processes with the ct DLL.
/// </summary>
/// <param name="dll32">The ctcore-x86.dll file.</param>
/// <param name="dll32Size">The size of the ctcore-x86.dll file.</param>
/// <param name="dll64">The ctcore-x64.dll file.</param>
/// <param name="dll64Size">The size of the ctcore-x64.dll file.</param>
/// <returns>
/// TRUE, if this function succeeds;
/// otherwise, FALSE.
/// </returns>
BOOL InjectAllProcesses(LPBYTE dll32, DWORD dll32Size, LPBYTE dll64, DWORD dll64Size);

/// <summary>
/// Retrieves a list of all processes where an ct header is present.
/// </summary>
/// <param name="ctProcesses">A buffer with CT_PROCESS structures to write the result to.</param>
/// <param name="count">A DWORD pointer with the number of structures in the buffer. The number of returned entries is written to this value.</param>
/// <returns>
/// TRUE, if this function succeeds;
/// otherwise, FALSE.
/// </returns>
BOOL GetCTProcesses(PCT_PROCESS ctProcesses, LPDWORD count);
/// <summary>
/// Detaches ct from the specified process.
/// </summary>
/// <param name="ctProcess">The process to detach ct from.</param>
/// <returns>
/// TRUE, if this function succeeds;
/// otherwise, FALSE.
/// </returns>
BOOL DetachInjectedProcess(PCT_PROCESS ctProcess);
/// <summary>
/// Detaches ct from the specified process.
/// </summary>
/// <param name="processId">The process ID to detach ct from.</param>
/// <returns>
/// TRUE, if this function succeeds;
/// otherwise, FALSE.
/// </returns>
BOOL DetachInjectedProcessById(DWORD processId);
/// <summary>
/// Detaches ct from all running processes.
/// </summary>
VOID DetachAllInjectedProcesses();
/// <summary>
/// Detaches the ct service from its host process.
/// </summary>
/// <returns>
/// TRUE, if this function succeeds;
/// otherwise, FALSE.
/// </returns>
BOOL DetachCTService();

#endif