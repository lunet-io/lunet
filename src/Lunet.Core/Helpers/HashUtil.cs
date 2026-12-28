// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using System.IO;
using System.IO.Hashing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Lunet.Helpers;

public static class HashUtil
{
    public static unsafe UInt128 HashString(string content)
    {
        return XxHash128.HashToUInt128(MemoryMarshal.Cast<char, byte>(content.AsSpan()));
    }

    public static string HashStringHex(string content)
    {
        var hash = HashString(content);
        Span<byte> bytes = stackalloc byte[16];
        MemoryMarshal.Write(bytes, hash);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// Computes the lowercase hexadecimal XxHash128 digest of the provided bytes.
    /// </summary>
    /// <param name="content">The byte span to hash.</param>
    /// <returns>A 32-character lowercase hexadecimal hash.</returns>
    public static string HashBytesHex(ReadOnlySpan<byte> content)
    {
        var hash = XxHash128.HashToUInt128(content);
        Span<byte> bytes = stackalloc byte[16];
        MemoryMarshal.Write(bytes, hash);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// Computes the lowercase hexadecimal XxHash128 digest of a stream.
    /// </summary>
    /// <param name="stream">The readable stream to hash.</param>
    /// <returns>A 32-character lowercase hexadecimal hash.</returns>
    public static string HashStreamHex(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var hasher = new XxHash128();
        hasher.Append(stream);
        Span<byte> bytes = stackalloc byte[16];
        MemoryMarshal.Write(bytes, hasher.GetCurrentHashAsUInt128());
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
