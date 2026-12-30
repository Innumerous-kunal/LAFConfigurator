using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

static class Master
{
    public const string Name = "VLAF_Skeleton";
    public const string Zip = Name+".zip";
    public const string Digest = "37637B34B12607AC3AC9BB18059F0204D28C25162037804FE597AB0D3C1A8C94";
    public static void Extract(string archive, string target)
    {
        using var file = File.OpenRead(archive);
        if (Convert.ToHexString(SHA256.HashData(file)) != Digest)
            throw new InvalidDataException("Choose the original VLAF_Skeleton.zip supplied for this trial.");
        file.Position = 0;
        ZipFile.ExtractToDirectory(file,target);
        foreach (var ext in new[]{".SLDASM",".SLDDRW"})
            if (!File.Exists(Path.Combine(target,Name+ext))) throw new InvalidDataException("Missing master "+ext);
    }
}
