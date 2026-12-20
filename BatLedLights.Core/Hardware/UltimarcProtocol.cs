using System;
using System.Collections.Generic;

namespace BatLedLights.Core.Hardware;

// What an Ultimarc LED board expects over USB, worked out from the MIT-licensed PacDriveSDK
// (github.com/benbaker76/PacDriveSDK) and written fresh. Everything here only builds bytes, so it can be checked
// without a board plugged in.

/// <summary>
/// The kind of board. The numbers are the device types in the PacDriveSDK.
/// </summary>
public enum BoardKind
{
    NanoLed = 4,
    PacLed64 = 5,
    UltimateIo = 6,
}

public static class UltimarcProtocol
{
    public const ushort VendorId = 0xD209;

    /// <summary>The kind and board number (1 for the first board, 2 for the second...) for a USB product id.</summary>
    public static (BoardKind Kind, int Id)? Identify(ushort vendorId, ushort productId)
    {
        if (vendorId != VendorId) return null;
        if (productId is >= 0x0410 and <= 0x0413) return (BoardKind.UltimateIo, productId - 0x0410 + 1);
        if (productId is >= 0x1401 and <= 0x1408) return (BoardKind.PacLed64, productId - 0x1401 + 1);
        if (productId is >= 0x1481 and <= 0x1484) return (BoardKind.NanoLed, productId - 0x1481 + 1);
        return null;
    }

    public static int LedCount(BoardKind kind) => kind switch
    {
        BoardKind.UltimateIo => 96,
        BoardKind.PacLed64 => 64,
        BoardKind.NanoLed => 60,
        _ => 0,
    };

    public static string DisplayName(BoardKind kind) => kind switch
    {
        BoardKind.UltimateIo => "I-PAC Ultimate I/O",
        BoardKind.PacLed64 => "PacLED64",
        BoardKind.NanoLed => "Nano-LED",
        _ => kind.ToString(),
    };

    /// <summary>The report number the board's small commands go in.</summary>
    public static byte CommandReportId(BoardKind kind) => kind == BoardKind.UltimateIo ? (byte)3 : (byte)0;

    /// <summary>The Ultimate I/O's second USB interface takes all 96 levels in one report with this number.</summary>
    public const byte BulkReportId = 4;
    public const int BulkReportLength = 97;

    // A command is the report number then four bytes. Port numbers here start at 0.

    /// <summary>One LED's level.</summary>
    public static byte[] SetOne(BoardKind kind, int port, byte level)
    {
        byte mask = kind == BoardKind.PacLed64 ? (byte)0x3F : (byte)0x7F;
        return Command(kind, (byte)(port & mask), level);
    }

    /// <summary>Every LED to the same level.</summary>
    public static byte[] SetEvery(BoardKind kind, byte level) => Command(kind, 0x80, level);

    /// <summary>How long the board takes to fade to a new level; the board keeps it for later commands. 0 is instant.</summary>
    public static byte[] FadeTime(BoardKind kind, byte time) => Command(kind, 0xC0, time);

    /// <summary>
    /// All levels at once on the Ultimate I/O's bulk interface: report 4, then one byte per LED.
    /// </summary>
    public static byte[] Bulk(IReadOnlyList<byte> levels)
    {
        var r = new byte[BulkReportLength];
        r[0] = BulkReportId;
        for (int i = 0; i < 96 && i < levels.Count; i++) r[i + 1] = levels[i];
        return r;
    }

    /// <summary>
    /// All levels at once on the command interface, for boards without a bulk interface: a start command, then
    /// two levels per command.
    /// </summary>
    public static List<byte[]> Batched(BoardKind kind, IReadOnlyList<byte> levels)
    {
        var list = new List<byte[]> { Command(kind, 0xFE, 0) };
        int count = LedCount(kind);
        for (int i = 0; i < count; i += 2)
            list.Add(Command(kind, At(levels, i), At(levels, i + 1)));
        return list;
    }

    static byte At(IReadOnlyList<byte> l, int i) => i < l.Count ? l[i] : (byte)0;

    static byte[] Command(BoardKind kind, byte a, byte b) => new[] { CommandReportId(kind), a, b, (byte)0, (byte)0 };
}
