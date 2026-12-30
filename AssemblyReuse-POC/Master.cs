using System.IO;

static class Master
{
    public const string Name = "VLAF_Skeleton";
    public const string Folder = @"D:\Projects\LAF\CAD\Skeleton files";

    public static string AssemblyPath(string folder) => Path.Combine(folder, Name + ".SLDASM");

    public static void CheckPackList(string folder, string[] paths)
    {
        string assembly = AssemblyPath(folder);
        foreach (string required in new[] { assembly, Path.ChangeExtension(assembly, ".SLDDRW") })
            if (!paths.Contains(required, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Pack and Go did not include " + required +
                    ". Check the drawing reference and SOLIDWORKS drawing search folders.");
    }

    public static string Validate(string folder)
    {
        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException("Skeleton folder unavailable: " + source);
        foreach (var ext in new[]{".SLDASM", ".SLDDRW"})
        {
            string path = Path.Combine(source, Name + ext);
            if (!File.Exists(path)) throw new FileNotFoundException("Missing skeleton file: " + path, path);
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length == 0) throw new InvalidDataException("Empty skeleton file: " + path);
        }
        return source;
    }

    public static bool ContainsFile(string folder, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
        string relative = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
