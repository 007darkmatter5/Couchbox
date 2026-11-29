using System.Reflection;

namespace Couchbox.Core;

public static class ImageInfo
{
    public static string Version()
    {
        const string path = "/etc/os-release";
        if (File.Exists(path))
        {
            foreach (var line in File.ReadAllLines(path))
            {
                const string key = "IMAGE_VERSION=";
                if (!line.StartsWith(key, StringComparison.Ordinal))
                {
                    continue;
                }

                var value = line[key.Length..].Trim().Trim('"');
                if (value.Length > 0)
                {
                    return value;
                }
            }
        }

        return Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "0.3.3";
    }
}
