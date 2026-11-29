#include "ctprocess.h"
#include "ctdef.h"
#include "ctwin.h"

WORD GetCTHeader(LPVOID *detachAddress)
{
	LPBYTE module = (LPBYTE)GetModuleHandleW(NULL);
	if (module)
	{
		WORD signature = *(LPWORD) & module[CT_HEADER_OFFSET + CT_HEADER_SIGNATURE_OFFSET];
		if (signature == CT_SIGNATURE || signature == CT_SERVICE_SIGNATURE || signature == CT_HELPER_SIGNATURE)
		{
			if (detachAddress) *detachAddress = (LPVOID) * (PDWORD64) & module[CT_HEADER_OFFSET + CT_HEADER_DETACH_OFFSET];
			return signature;
		}
	}

	return 0;
}
BOOL GetCTHeaderInfo(WORD *buildNumber, WORD *featureMask)
{
	if (buildNumber) *buildNumber = 0;
	if (featureMask) *featureMask = 0;

	LPBYTE module = (LPBYTE)GetModuleHandleW(NULL);
	if (module)
	{
		WORD signature = *(LPWORD)&module[CT_HEADER_OFFSET + CT_HEADER_SIGNATURE_OFFSET];
		if (signature == CT_SIGNATURE || signature == CT_SERVICE_SIGNATURE || signature == CT_HELPER_SIGNATURE)
		{
			if (buildNumber) *buildNumber = *(LPWORD)&module[CT_HEADER_OFFSET + CT_HEADER_BUILD_OFFSET];
			if (featureMask) *featureMask = *(LPWORD)&module[CT_HEADER_OFFSET + CT_HEADER_MASK_OFFSET];
			return TRUE;
		}
	}

	return FALSE;
}
BOOL WriteCTHeader(WORD signature, LPVOID detachAddress, WORD buildNumber, WORD featureMask)
{
	BOOL result = FALSE;

	// Store the ct header in the main module.
	LPBYTE module = (LPBYTE)GetModuleHandleW(NULL);
	if (module)
	{
		// The ct header is written over the DOS header area.
		LPWORD signaturePtr = (LPWORD)&module[CT_HEADER_OFFSET + CT_HEADER_SIGNATURE_OFFSET];

		// Do not write the signature, if this process already has an ct signature.
		if (*signaturePtr != CT_SIGNATURE && *signaturePtr != CT_SERVICE_SIGNATURE && *signaturePtr != CT_HELPER_SIGNATURE)
		{
			DWORD oldProtect;
			if (VirtualProtect(signaturePtr, CT_HEADER_SIZE, PAGE_READWRITE, &oldProtect))
			{
				// Check again right before writing to mitigate a race condition.
				if (*signaturePtr != CT_SIGNATURE && *signaturePtr != CT_SERVICE_SIGNATURE && *signaturePtr != CT_HELPER_SIGNATURE)
				{
					// The current process is now marked as injected and therefore, cannot be injected again.
					*signaturePtr = signature;

					// Write a function pointer that can be invoked using NtCreateThreadEx to detach the injected library gracefully.
					*(PDWORD64)&module[CT_HEADER_OFFSET + CT_HEADER_DETACH_OFFSET] = (DWORD64)detachAddress;

					// Build number and installed feature mask: a stale copy (different build) or a copy
					// with the wrong subset of hooks can be recognised by the injector without guessing.
					*(LPWORD)&module[CT_HEADER_OFFSET + CT_HEADER_BUILD_OFFSET] = buildNumber;
					*(LPWORD)&module[CT_HEADER_OFFSET + CT_HEADER_MASK_OFFSET] = featureMask;

					VirtualProtect(signaturePtr, CT_HEADER_SIZE, oldProtect, &oldProtect);
					result = TRUE;
				}
			}
		}
	}

	return result;
}
VOID RemoveCTHeader()
{
	LPBYTE module = (LPBYTE)GetModuleHandleW(NULL);
	if (module)
	{
		LPWORD signaturePtr = (LPWORD)&module[CT_HEADER_OFFSET + CT_HEADER_SIGNATURE_OFFSET];

		DWORD oldProtect;
		if (VirtualProtect(signaturePtr, CT_HEADER_SIZE, PAGE_READWRITE, &oldProtect))
		{
			// Remove the ct header by overwriting the DOS header area.
			i_memset(signaturePtr, 0, CT_HEADER_SIZE);

			VirtualProtect(signaturePtr, CT_HEADER_SIZE, oldProtect, &oldProtect);
		}
	}
}
