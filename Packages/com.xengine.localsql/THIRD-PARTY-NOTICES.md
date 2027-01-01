# Third-Party Notices (`com.xengine.localsql`)

This package bundles the official source amalgamation of **SQLite3 Multiple Ciphers v2.8.0**
(based on **SQLite 3.54.1**) under `Native/sqlite3mc/` and compiled native libraries under
`Plugins/`.

- **SQLite3 Multiple Ciphers v2.8.0**: Copyright (c) 2019-2026 Ulrich Telle — licensed under the
  **MIT License** (`Native/sqlite3mc/LICENSE`).
- **SQLite 3.54.1**: Dedicated to the **Public Domain** by the SQLite authors.
- **Embedded cryptographic and utility components** bundled inside `sqlite3mc_amalgamation.c`
  (libaegis, libsodium ChaCha20/Poly1305, ascon-c, Argon2, BearSSL AES, Botan vpaes, miniz, SHA-2,
  fast-pbkdf2, MD5, SHA-1, Rijndael, sqleet ChaCha20/Poly1305): full attribution and license
  texts are reproduced verbatim in `Native/sqlite3mc/THIRD_PARTY_NOTICES.md` and
  `Native/sqlite3mc/licenses/`.

No commercial asset store code, external OpenSSL/BoringSSL runtime, or `System.Data` dependency is
included in this package.
