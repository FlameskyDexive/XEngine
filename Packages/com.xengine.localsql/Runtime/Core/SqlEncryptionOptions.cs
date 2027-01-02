// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Text;

namespace XEngine.LocalSql;

/// <summary>
/// Built-in whole-database encryption schemes supported by SQLite3 Multiple Ciphers v2.8.0.
/// </summary>
public enum SqlCipherAlgorithm
{
    /// <summary>Default cipher compiled into the native library (ChaCha20-Poly1305 AEAD).</summary>
    Default = 0,
    /// <summary>wxSQLite3 AES-128-CBC.</summary>
    Aes128Cbc = 1,
    /// <summary>wxSQLite3 AES-256-CBC.</summary>
    Aes256Cbc = 2,
    /// <summary>sqleet ChaCha20-Poly1305 AEAD (recommended for speed, ARM/x64 parity, and tamper detection).</summary>
    ChaCha20 = 3,
    /// <summary>SQLCipher v1–v4 compatibility mode (defaults to v4).</summary>
    SqlCipher = 4,
    /// <summary>Legacy RC4 (only for reading historical databases; not recommended for new databases).</summary>
    Rc4 = 5,
    /// <summary>Ascon-128 AEAD.</summary>
    Ascon128 = 6,
    /// <summary>AEGIS AEAD family.</summary>
    Aegis = 7,
    /// <summary>AES-256-GCM AEAD.</summary>
    Aes256Gcm = 8,
}

/// <summary>
/// Configuration for whole-database encryption using SQLite3 Multiple Ciphers.
/// Supply either <see cref="Passphrase"/> or <see cref="RawKey"/>.
/// </summary>
public sealed class SqlEncryptionOptions
{
    public string? Passphrase { get; init; }
    public byte[]? RawKey { get; init; }
    public SqlCipherAlgorithm Algorithm { get; init; } = SqlCipherAlgorithm.ChaCha20;

    /// <summary>SQLCipher compatibility version (1..4) when <see cref="Algorithm"/> is <see cref="SqlCipherAlgorithm.SqlCipher"/>.</summary>
    public int SqlCipherLegacy { get; init; } = 4;

    /// <summary>Optional KDF iteration count override (cipher-specific).</summary>
    public int? KdfIterations { get; init; }

    public bool HasKey =>
        (RawKey != null && RawKey.Length > 0) ||
        !string.IsNullOrEmpty(Passphrase);

    public static SqlEncryptionOptions ChaCha20(string passphrase)
    {
        ArgumentException.ThrowIfNullOrEmpty(passphrase);
        return new SqlEncryptionOptions { Passphrase = passphrase, Algorithm = SqlCipherAlgorithm.ChaCha20 };
    }

    public static SqlEncryptionOptions Aes256Gcm(string passphrase)
    {
        ArgumentException.ThrowIfNullOrEmpty(passphrase);
        return new SqlEncryptionOptions { Passphrase = passphrase, Algorithm = SqlCipherAlgorithm.Aes256Gcm };
    }

    public static SqlEncryptionOptions Aes256Cbc(string passphrase)
    {
        ArgumentException.ThrowIfNullOrEmpty(passphrase);
        return new SqlEncryptionOptions { Passphrase = passphrase, Algorithm = SqlCipherAlgorithm.Aes256Cbc };
    }

    public static SqlEncryptionOptions SqlCipher(string passphrase, int legacyVersion = 4)
    {
        ArgumentException.ThrowIfNullOrEmpty(passphrase);
        if (legacyVersion is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(legacyVersion), "SQLCipher legacy version must be between 1 and 4.");
        return new SqlEncryptionOptions
        {
            Passphrase = passphrase,
            Algorithm = SqlCipherAlgorithm.SqlCipher,
            SqlCipherLegacy = legacyVersion,
        };
    }

    public static SqlEncryptionOptions FromRawKey(byte[] rawKey, SqlCipherAlgorithm algorithm = SqlCipherAlgorithm.ChaCha20)
    {
        ArgumentNullException.ThrowIfNull(rawKey);
        if (rawKey.Length == 0)
            throw new ArgumentException("Raw key cannot be empty.", nameof(rawKey));
        byte[] copy = new byte[rawKey.Length];
        Buffer.BlockCopy(rawKey, 0, copy, 0, rawKey.Length);
        return new SqlEncryptionOptions { RawKey = copy, Algorithm = algorithm };
    }

    internal byte[] GetKeyBytes()
    {
        if (RawKey != null && RawKey.Length > 0)
        {
            byte[] copy = new byte[RawKey.Length];
            Buffer.BlockCopy(RawKey, 0, copy, 0, RawKey.Length);
            return copy;
        }
        return string.IsNullOrEmpty(Passphrase)
            ? Array.Empty<byte>()
            : Encoding.UTF8.GetBytes(Passphrase);
    }

    internal string GetCipherPragmaName() => Algorithm switch
    {
        SqlCipherAlgorithm.Aes128Cbc => "aes128cbc",
        SqlCipherAlgorithm.Aes256Cbc => "aes256cbc",
        SqlCipherAlgorithm.ChaCha20 => "chacha20",
        SqlCipherAlgorithm.SqlCipher => "sqlcipher",
        SqlCipherAlgorithm.Rc4 => "rc4",
        SqlCipherAlgorithm.Ascon128 => "ascon128",
        SqlCipherAlgorithm.Aegis => "aegis",
        SqlCipherAlgorithm.Aes256Gcm => "aes256gcm",
        _ => "chacha20",
    };

    /// <summary>Formats a SQL literal representing the key (hex blob for RawKey, single-quoted UTF-8 for Passphrase).</summary>
    internal string FormatSqlKeyLiteral()
    {
        if (RawKey != null && RawKey.Length > 0)
            return "x'" + Convert.ToHexString(RawKey) + "'";
        string escaped = (Passphrase ?? string.Empty).Replace("'", "''", StringComparison.Ordinal);
        return "'" + escaped + "'";
    }
}
