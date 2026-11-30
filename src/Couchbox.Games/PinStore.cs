using System.Security.Cryptography;
using System.Text;

namespace Couchbox.Games;

/// <summary>The Settings PIN. Four digits, stored as a salted hash on /var. The digits are not kept.</summary>
public sealed class PinStore
{
    private readonly string _path;

    public PinStore(string path) => _path = path;

    public bool Exists => File.Exists(_path);

    public void Set(string pin)
    {
        if (pin.Length != 4 || pin.Any(ch => !char.IsDigit(ch)))
        {
            throw new InvalidDataException("PIN");
        }

        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Hash(pin, salt);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, Convert.ToHexString(salt) + " " + Convert.ToHexString(hash) + "\n");
    }

    public bool Check(string pin)
    {
        if (!File.Exists(_path) || pin.Length != 4)
        {
            return false;
        }

        var parts = File.ReadAllText(_path).Trim().Split(' ');
        if (parts.Length < 2)
        {
            return false;
        }

        var salt = Convert.FromHexString(parts[0]);
        var expected = Convert.FromHexString(parts[1]);
        var actual = Hash(pin, salt);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static byte[] Hash(string pin, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, 100_000, HashAlgorithmName.SHA256, 32);
}
