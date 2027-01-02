/* Compatibility header for OpenHarmony (ohos-sdk) musl sysroots that omit explicit_bzero.
 * Passed via clang -include so upstream sqlite3mc_amalgamation.c stays unmodified. */
#ifndef XENGINE_LOCALSQL_OHOS_COMPAT_H
#define XENGINE_LOCALSQL_OHOS_COMPAT_H

#include <stddef.h>

static inline void explicit_bzero(void* s, size_t n)
{
    volatile unsigned char* p = (volatile unsigned char*)s;
    while (n-- > 0)
    {
        *p++ = 0;
    }
}

#endif /* XENGINE_LOCALSQL_OHOS_COMPAT_H */
