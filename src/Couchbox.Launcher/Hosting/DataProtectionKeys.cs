using System.Xml;
using System.Xml.Linq;
using Couchbox.Games;
using Microsoft.AspNetCore.DataProtection.Repositories;

namespace Couchbox.Launcher.Hosting;

/// <summary>
/// ASP.NET data-protection keys live under the couch user's home on /var.
/// A power cut can leave a key file empty. One unreadable file makes the
/// whole key ring fail, and the launcher page then cannot render.
/// </summary>
public static class DataProtectionKeys
{
    public static string Directory()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
        {
            home = "/var/home/couch";
        }

        return Path.Combine(home, ".aspnet", "DataProtection-Keys");
    }

    /// <summary>Delete key files that are not XML. Returns how many were removed.</summary>
    public static int DropBroken(string directory)
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return 0;
        }

        var dropped = 0;
        foreach (var path in System.IO.Directory.EnumerateFiles(directory))
        {
            if (IsKeyXml(path))
            {
                continue;
            }

            try
            {
                File.Delete(path);
                dropped++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return dropped;
    }

    public static bool IsKeyXml(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var document = XDocument.Load(stream, LoadOptions.None);
            return document.Root is not null;
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// Writes each key with a fsync and a rename, so a power cut cannot leave an empty key file.
/// </summary>
public sealed class DurableKeyRepository : IXmlRepository
{
    private readonly string _directory;

    public DurableKeyRepository(string directory) => _directory = directory;

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        if (!Directory.Exists(_directory))
        {
            return [];
        }

        var list = new List<XElement>();
        foreach (var path in Directory.EnumerateFiles(_directory, "*.xml"))
        {
            if (!DataProtectionKeys.IsKeyXml(path))
            {
                continue;
            }

            list.Add(XElement.Load(path));
        }

        return list;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        var name = new string((friendlyName ?? "").Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_').ToArray());
        if (name.Length == 0)
        {
            name = Guid.NewGuid().ToString("N");
        }

        DurableFile.Write(Path.Combine(_directory, name + ".xml"), element.ToString(SaveOptions.DisableFormatting));
    }
}
