#include "ctmindef.h"
#include "ctdef.h"
#ifndef _WINDOWAFFINITY_H
#define _WINDOWAFFINITY_H

/// <summary>
/// Records the feature subset that was requested at injection time. When CT_FEATURE_HIDE_CAPTURE is
/// not set, the whole module stays passive: no affinity changes, no taskbar style flips.
/// </summary>
/// <param name="featureMask">The installed feature mask (CT_FEATURE_*).</param>
VOID SetWindowAffinityFeatures(DWORD featureMask);
/// <summary>
/// Applies the configured capture exclusion to a single window of the current process.
/// Does nothing for windows of other processes, for invisible windows, or when the feature is off.
/// </summary>
/// <param name="hwnd">The window to apply the capture exclusion to.</param>
VOID ApplyWindowAffinity(HWND hwnd);
/// <summary>
/// Applies the capture exclusion to every visible window of the current process.
/// Called once after the hooks are attached, so already existing windows are covered.
/// </summary>
VOID MaintainWindowAffinity();
/// <summary>
/// Re-reads the configuration values if the cached values are older than the cache lifetime.
/// </summary>
VOID RefreshWindowAffinityConfig();
/// <summary>
/// Puts back everything this module changed on the windows of the current process (taskbar style and
/// capture exclusion). Called while unloading, before the hooks are detached, so a detach leaves no
/// trace in other programs' UI.
/// </summary>
VOID RestoreWindowState();

#endif
