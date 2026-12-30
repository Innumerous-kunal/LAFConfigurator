using System.IO;

static class Master
{
    public const string Output = @"C:\Innumaeours\01-STANDARD\WASHING MACHINE\Output Folder";
    public const string Assembly = Output + @"\WO-99\changeparts\10ml (sr1)\201019100022622.SLDASM";
    public const string Json = Output + @"\01-WO Database\WO Configuration loader";

    public static void CheckPackList(string assembly, string[] paths)
    {
        if (!paths.Contains(assembly, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Pack and Go omitted the selected master: " + assembly);
    }

    // The master can reference purchased components in other CAD libraries.
    // Use the paths SOLIDWORKS resolves, never substitute a file by basename.
    public static string[] PlanPack(string source, string[] paths, string folder, string code)
    {
        CheckPackList(source, paths);
        var assembly = source;
        var drawing = Path.ChangeExtension(assembly, ".SLDDRW");
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
                throw new FileNotFoundException("Missing or inaccessible Pack and Go source: " + path +
                    ". Resolve this reference in the skeleton assembly before retrying.", path);
            var name = string.Equals(path, assembly, StringComparison.OrdinalIgnoreCase) ? code + ".SLDASM" :
                       string.Equals(path, drawing, StringComparison.OrdinalIgnoreCase) ? code + ".SLDDRW" :
                       Path.GetFileName(path);
            var dest = Path.Combine(folder, name);
            if (!destinations.Add(dest))
                throw new InvalidDataException("Conflicting Pack and Go filename: " + name);
            result.Add(dest);
        }
        return result.ToArray();
    }

    public static string Validate(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".SLDASM",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select the full path to the master assembly.");
        if (!File.Exists(path)) throw new FileNotFoundException("Get the master and its references in the local PDM view: " + path, path);
        if (new FileInfo(path).Length==0) throw new InvalidDataException("Empty master: "+path);
        return Path.GetFullPath(path);
    }

    public static bool ContainsFile(string folder, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
        string relative = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
