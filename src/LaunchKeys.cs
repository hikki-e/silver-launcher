using System.Security.Cryptography;
using System.Text;

namespace SilverLauncher;

public sealed record LaunchKeys(string Key, string Iv, string Env)
{
    private const int KeyLength = 24;
    private const int IvLength = 16;

    public static LaunchKeys Find(ReadOnlySpan<byte> exe, LaunchInfo info)
    {
        var keyHash = Convert.FromHexString(info.KeySha256);
        var ivHash = Convert.FromHexString(info.IvSha256);
        string? key = null;
        string? iv = null;
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];

        for (var start = 0; start < exe.Length && (key is null || iv is null); start++)
        {
            var length = 0;
            while (start + length < exe.Length && char.IsAsciiLetterOrDigit((char)exe[start + length])) length++;
            if (length is KeyLength or IvLength)
            {
                var text = exe.Slice(start, length);
                SHA256.HashData(text, hash);
                if (hash.SequenceEqual(keyHash)) key = Encoding.ASCII.GetString(text);
                if (hash.SequenceEqual(ivHash)) iv = Encoding.ASCII.GetString(text);
            }
            start += length;
        }

        return key is not null && iv is not null
            ? new LaunchKeys(key, iv, info.Env)
            : throw new UserError("The launch key is not in this client version. client.json needs an update.");
    }
}
