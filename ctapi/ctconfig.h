#include "ctmindef.h"
#include "clist.h"
#ifndef _CTCONFIG_H
#define _CTCONFIG_H

/// <summary>
/// Defines the global configuration for ct.
/// </summary>
typedef struct _CT_CONFIG
{
	/// <summary>
	/// A list of file paths to start when windows starts.
	/// </summary>
	PSTRING_LIST StartupFiles;
	/// <summary>
	/// A list of process ID's to hide in addition to processes hidden by the prefix.
	/// </summary>
	PINTEGER_LIST HiddenProcessIds;
	/// <summary>
	/// A list of process names to hide in addition to processes hidden by the prefix.
	/// </summary>
	PSTRING_LIST HiddenProcessNames;
	/// <summary>
	/// A list of file or directory full paths to hide in addition to files and directories hidden by the prefix.
	/// </summary>
	PSTRING_LIST HiddenPaths;
	/// <summary>
	/// A list of registry key or value full paths to hide in addition to registry keys and values hidden by the prefix.
	/// </summary>
	PSTRING_LIST HiddenRegistryPaths;
	/// <summary>
	/// A list of service names to hide in addition to services hidden by the prefix.
	/// </summary>
	PSTRING_LIST HiddenServiceNames;
	/// <summary>
	/// A list of local TCP ports to hide.
	/// </summary>
	PINTEGER_LIST HiddenTcpLocalPorts;
	/// <summary>
	/// A list of remote TCP ports to hide.
	/// </summary>
	PINTEGER_LIST HiddenTcpRemotePorts;
	/// <summary>
	/// A list of UDP ports to hide.
	/// </summary>
	PINTEGER_LIST HiddenUdpPorts;
	/// <summary>
	/// A list of SAM user names to hide.
	/// </summary>
	PSTRING_LIST HiddenUserNames;
	/// <summary>
	/// Process names that must always be excluded from screen capture.
	/// </summary>
	PSTRING_LIST ForceCaptureNames;
	/// <summary>
	/// Process names that must never be excluded from screen capture.
	/// </summary>
	PSTRING_LIST NoCaptureNames;
} CT_CONFIG, *PCT_CONFIG;

/// <summary>
/// Loads the global configuration for ct.
/// </summary>
/// <returns>
/// A newly allocated CT_CONFIG structure.
/// </returns>
PCT_CONFIG LoadCTConfig();
/// <summary>
/// Deletes the specified CT_CONFIG structure.
/// </summary>
/// <param name="config">The CT_CONFIG structure to delete.</param>
VOID DeleteCTConfig(PCT_CONFIG config);
/// <summary>
/// Compares two CT_CONFIG structures for equality.
/// </summary>
/// <param name="configA">The first CT_CONFIG structure.</param>
/// <param name="configB">The second CT_CONFIG structure.</param>
/// <returns>
/// TRUE, if both CT_CONFIG structures are equal;
/// otherwise, FALSE.
/// </returns>
BOOL CompareCTConfig(PCT_CONFIG configA, PCT_CONFIG configB);
/// <summary>
/// Creates the ct configuration registry key with full access to all users.
/// </summary>
/// <returns>
/// TRUE, if this function succeeds;
/// otherwise, FALSE.
/// </returns>
BOOL InstallCTConfig();
/// <summary>
/// Deletes the ct configuration from the registry.
/// </summary>
VOID UninstallCTConfig();

#endif