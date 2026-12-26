#if PDM
using System;
using System.Collections.Generic;
using EPDM.Interop.epdm;
namespace LAFConfigurator.Services.Reuse
{
    public static class VaultListing
    {
        // Use the existing PdmService.Vault. Absence of visible hits does not establish coverage.
        public static IEnumerable<Part> Read(IEdmVault5 vault, string generatedFolder,
            Func<IEdmFile5,IEdmFolder5,Part> inspectVerifiedVersion)
        {
            if(vault==null || !vault.IsLoggedIn || inspectVerifiedVersion==null ||
               String.IsNullOrWhiteSpace(generatedFolder)) throw new InvalidOperationException("Vault or inspector unavailable");
            var folder=vault.GetFolderFromPath(generatedFolder);
            if(folder==null || folder.ID==vault.RootFolder.ID) throw new InvalidOperationException("Select a dedicated generated folder");
            IEdmSearch5 search=vault.CreateSearch();
            search.StartFolderID=folder.ID;
            search.Recursive=true;
            search.FindFiles=true;
            search.FindFolders=false;
            search.FileName="*.sldprt";
            for(var row=search.GetFirstResult();row!=null;row=search.GetNextResult())
            {
                IEdmFolder5 parent;
                var file=vault.GetFileFromPath(row.Path,out parent);
                if(file==null || parent==null) throw new InvalidOperationException("Cannot resolve vault record");
                var version=file.CurrentVersion;
                if(file.IsLocked || version<1) throw new InvalidOperationException("Pending or locked record: "+file.Name);
                var part=inspectVerifiedVersion(file,parent);
                if(part==null || version!=file.CurrentVersion || file.IsLocked ||
                   file.GetLocalVersionNo(parent.ID)!=version)
                    throw new InvalidOperationException("Unverified local version: "+file.Name);
                part.VaultIdentity=vault.Name+"/"+file.ID;
                part.FileName=file.Name;
                part.Version=version.ToString();
                yield return part;
            }
        }
    }
}
#endif
