#include "ctmindef.h"
#ifndef _CTHEADER_H
#define _CTHEADER_H

/// <summary>
/// Retrieves the ct header from the current process.
/// </summary>
/// <param name="detachAddress">If applicable, a pointer to a function pointer to write the detach address to.</param>
/// <returns>
/// The signature (CT_SIGNATURE, CT_SERVICE_SIGNATURE, or CT_HELPER_SIGNATURE) from the current process, or 0, if the current process does not have an ct header.
/// </returns>
WORD GetCTHeader(LPVOID *detachAddress);
/// <summary>
/// Retrieves the build number and feature mask stored in the ct header of the current process.
/// </summary>
/// <param name="buildNumber">Receives the payload build number, or 0 if the header is absent.</param>
/// <param name="featureMask">Receives the installed feature mask, or 0 if the header is absent.</param>
/// <returns>
/// TRUE, if the current process has an ct header.
/// </returns>
BOOL GetCTHeaderInfo(WORD *buildNumber, WORD *featureMask);
/// <summary>
/// Writes the ct header to the current process.
/// </summary>
/// <param name="signature">The signature to be written. This is either CT_SIGNATURE, CT_SERVICE_SIGNATURE or CT_HELPER_SIGNATURE.</param>
/// <param name="detachAddress">If applicable, a function pointer that can be invoked remotely to gracefully detach the injected library.</param>
/// <param name="buildNumber">The payload build number, so a stale in-memory copy can be recognised.</param>
/// <param name="featureMask">The feature mask requested at injection time.</param>
/// <returns>
/// TRUE, if the header was written;
/// otherwise, FALSE.
/// </returns>
BOOL WriteCTHeader(WORD signature, LPVOID detachAddress, WORD buildNumber, WORD featureMask);
/// <summary>
/// Removes the ct header from the current process.
/// </summary>
VOID RemoveCTHeader();

#endif
