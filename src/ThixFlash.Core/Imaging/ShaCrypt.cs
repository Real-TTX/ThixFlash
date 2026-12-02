using System.Security.Cryptography;
using System.Text;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// The password hashes Linux keeps in /etc/shadow: SHA-512 crypt ("$6$salt$…", Ulrich Drepper's specification, 5000 rounds), as the Raspberry
/// Pi setup (userconf, cloud-init) wants them – the password itself never goes onto the card. And the WPA key of a Wi-Fi (PBKDF2-SHA1).
/// </summary>
internal static class ShaCrypt
{
    private const string Alphabet = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const int Rounds = 5000;

    /// <summary>"$6$&lt;salt&gt;$&lt;86 characters&gt;" with a random salt of 16 characters.</summary>
    public static string Hash(string password) => Hash(password, RandomSalt());

    public static string Hash(string password, string salt)
    {
        var key = Encoding.UTF8.GetBytes(password);
        var saltBytes = Encoding.UTF8.GetBytes(salt.Length > 16 ? salt[..16] : salt);

        // B = SHA512(P S P)
        var b = SHA512.HashData([.. key, .. saltBytes, .. key]);

        // A = SHA512(P S B… (len P bytes) then per bit of len P: B or P)
        using var a = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        a.AppendData(key);
        a.AppendData(saltBytes);
        AppendRepeated(a, b, key.Length);
        for (var length = key.Length; length > 0; length >>= 1)
        {
            a.AppendData((length & 1) != 0 ? b : key);
        }

        var c = a.GetHashAndReset();

        // P' and S'
        using var dp = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        for (var index = 0; index < key.Length; index++)
        {
            dp.AppendData(key);
        }

        var pBytes = Repeat(dp.GetHashAndReset(), key.Length);
        using var ds = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        for (var index = 0; index < 16 + c[0]; index++)
        {
            ds.AppendData(saltBytes);
        }

        var sBytes = Repeat(ds.GetHashAndReset(), saltBytes.Length);

        using var round = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        for (var index = 0; index < Rounds; index++)
        {
            round.AppendData((index & 1) != 0 ? pBytes : c);
            if (index % 3 != 0)
            {
                round.AppendData(sBytes);
            }

            if (index % 7 != 0)
            {
                round.AppendData(pBytes);
            }

            round.AppendData((index & 1) != 0 ? c : pBytes);
            c = round.GetHashAndReset();
        }

        var text = new StringBuilder("$6$").Append(Encoding.UTF8.GetString(saltBytes)).Append('$');
        int[][] groups =
        [
            [0, 21, 42], [22, 43, 1], [44, 2, 23], [3, 24, 45], [25, 46, 4], [47, 5, 26], [6, 27, 48], [28, 49, 7], [50, 8, 29], [9, 30, 51], [31, 52, 10],
            [53, 11, 32], [12, 33, 54], [34, 55, 13], [56, 14, 35], [15, 36, 57], [37, 58, 16], [59, 17, 38], [18, 39, 60], [40, 61, 19], [62, 20, 41],
        ];
        foreach (var group in groups)
        {
            Encode(text, c[group[0]], c[group[1]], c[group[2]], 4);
        }

        Encode(text, 0, 0, c[63], 2);
        return text.ToString();
    }

    /// <summary>The WPA-PSK of a Wi-Fi: PBKDF2-SHA1(password, name, 4096) as 64 hex digits (what wpa_supplicant and netplan take).</summary>
    public static string WifiKey(string ssid, string password) =>
        Convert.ToHexStringLower(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(ssid), 4096, HashAlgorithmName.SHA1, 32));

    private static void AppendRepeated(IncrementalHash hash, byte[] block, int length)
    {
        for (; length > 64; length -= 64)
        {
            hash.AppendData(block);
        }

        hash.AppendData(block, 0, length);
    }

    private static byte[] Repeat(byte[] digest, int length)
    {
        var result = new byte[length];
        for (var index = 0; index < length; index++)
        {
            result[index] = digest[index % digest.Length];
        }

        return result;
    }

    private static void Encode(StringBuilder text, byte b2, byte b1, byte b0, int count)
    {
        var word = (b2 << 16) | (b1 << 8) | b0;
        for (var index = 0; index < count; index++)
        {
            text.Append(Alphabet[word & 0x3F]);
            word >>= 6;
        }
    }

    private static string RandomSalt()
    {
        var salt = new char[16];
        for (var index = 0; index < salt.Length; index++)
        {
            salt[index] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return new string(salt);
    }
}
