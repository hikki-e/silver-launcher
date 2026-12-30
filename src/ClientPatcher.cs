using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SilverLauncher;

public sealed record Patch(string Name, byte[] Original, byte[] Replacement, long Rva);

public static class ClientPatcher
{
    public static Patch[] Find(byte[] exe, ClientInfo info, string server, string publicKey)
    {
        var wanted = info.PublicKeys.Select(key => (Name: $"SDK key {key.Value[36..44]}", key.Value, New: publicKey, key.Utf16))
            .Concat(info.Urls.Select(url => (Name: url.Key, Value: url.Key, New: server + url.Value, Utf16: false)));

        return [.. wanted.Select(item => {
            if (item.New.Length > item.Value.Length) throw new UserError($"The replacement for {item.Name} is too long.");
            var encoding = item.Utf16 ? Encoding.Unicode : Encoding.ASCII;
            var original = encoding.GetBytes(item.Value + '\0');
            var replacement = encoding.GetBytes(item.New.PadRight(item.Value.Length + 1, '\0'));

            var offset = exe.AsSpan().IndexOf(original);
            if (offset < 0) throw new UserError($"{item.Name} is not in this client version. client.json needs an update.");
            if (exe.AsSpan(offset + 1).IndexOf(original) >= 0) throw new UserError($"{item.Name} is in the client more than once.");
            return new Patch(item.Name, original, replacement, ToRva(exe, offset));
        })];
    }

    public static void Apply(Process client, IReadOnlyList<Patch> patches)
    {
        var module = client.MainModule!.BaseAddress;
        foreach (var patch in patches)
        {
            var address = module + (nint)patch.Rva;
            if (!Read(client, address, patch.Original.Length).AsSpan().SequenceEqual(patch.Original))
                throw new UserError($"{patch.Name} is not where it should be in the running client.");

            var size = (nuint)patch.Replacement.Length;
            Check(VirtualProtectEx(client.SafeHandle, address, size, PageReadWrite, out var old));
            Check(WriteProcessMemory(client.SafeHandle, address, patch.Replacement, size, out _));
            Check(VirtualProtectEx(client.SafeHandle, address, size, old, out _));
        }
    }

    public static bool IsApplied(Process client, IReadOnlyList<Patch> patches)
    {
        var module = client.MainModule!.BaseAddress;
        return patches.All(patch => Read(client, module + (nint)patch.Rva, patch.Replacement.Length).AsSpan().SequenceEqual(patch.Replacement));
    }

    private static long ToRva(ReadOnlySpan<byte> exe, int offset)
    {
        var pe = BinaryPrimitives.ReadInt32LittleEndian(exe[0x3C..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(exe[(pe + 6)..]);
        var table = pe + 24 + BinaryPrimitives.ReadUInt16LittleEndian(exe[(pe + 20)..]);
        for (var i = 0; i < count; i++)
        {
            var section = exe[(table + i * 40)..];
            var address = BinaryPrimitives.ReadUInt32LittleEndian(section[12..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(section[16..]);
            var start = BinaryPrimitives.ReadUInt32LittleEndian(section[20..]);
            if (offset >= start && offset < (long)start + size) return address + (offset - start);
        }
        throw new UserError("The client exe has an unknown layout.");
    }

    private static byte[] Read(Process client, nint address, int length)
    {
        var buffer = new byte[length];
        Check(ReadProcessMemory(client.SafeHandle, address, buffer, (nuint)length, out _));
        return buffer;
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Win32Exception();
    }

    private const uint PageReadWrite = 0x04;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(SafeHandle process, nint address, byte[] buffer, nuint size, out nuint read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(SafeHandle process, nint address, byte[] buffer, nuint size, out nuint written);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtectEx(SafeHandle process, nint address, nuint size, uint protect, out uint old);
}
