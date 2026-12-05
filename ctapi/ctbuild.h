#ifndef _CTBUILD_H
#define _CTBUILD_H

// Single source of truth for the payload build identity.
// CurtainConsole generates BuildInfo.g.cs from this file at compile time (see CurtainConsole.csproj),
// so the header build number and the console's expected build number can never drift apart.

#define CT_VERSION_STRING "1.9.10"

// Written into the ct header (main module +40, WORD at +10) so an injector can tell a stale
// in-memory copy from the current build. Must fit in a WORD (<= 65535).
#define CT_BUILD_NUMBER 1930

#define CT_BUILD_TIME "2026-12-05 11:12"

#endif
