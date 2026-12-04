using LAFConfigurator.Services.Infrastructure;
using SolidWorks.Interop.sldworks;
using System;
using System.Collections.Generic;
using System.IO;

namespace LAFConfigurator.Services
{
    public class ComponentService
    {
        private readonly SldWorks _swApp;

        public ComponentService(
            SldWorks swApp)
        {
            _swApp = swApp;
        }

        /// <summary>
        /// Finds a component anywhere in the assembly tree (all levels) whose file
        /// name (without extension) matches the part code. Used to resolve mate
        /// parents/children by code, whether they were just inserted or already live
        /// inside the master assembly. Returns null (logged) when not found.
        /// </summary>
        public Component2 FindComponentByCode(AssemblyDoc assembly, string partCode, bool logMissing = true)
        {
            if (assembly == null || string.IsNullOrWhiteSpace(partCode))
                return null;

            object[] components = (object[])assembly.GetComponents(false); // false = all levels

            if (components == null)
                return null;

            Component2 match = null;
            int matchCount = 0;

            foreach (object o in components)
            {
                Component2 comp = o as Component2;
                if (comp == null)
                    continue;

                string path = comp.GetPathName();
                if (string.IsNullOrEmpty(path))
                    continue;

                string name = Path.GetFileNameWithoutExtension(path);

                if (string.Equals(name, partCode, StringComparison.OrdinalIgnoreCase))
                {
                    if (match == null)
                        match = comp;
                    matchCount++;
                }
            }

            if (match == null)
            {
                if (logMissing)
                    LoggerService.Warning("ComponentService", "Component not found by code: " + partCode);
            }
            else if (matchCount > 1)
                LoggerService.Warning("ComponentService",
                    $"Multiple ({matchCount}) components match code '{partCode}'; using the first.");

            return match;
        }

        /// <summary>
        /// Returns EVERY component in the tree (all levels) whose file name matches the
        /// part code. Used when a code exists more than once - typically because a sheet
        /// inserts a fresh copy of a part that is ALSO embedded in the master (conveyor
        /// end plate, HMI unit). The caller hides the old copy/copies and mates the fresh
        /// one, so it needs the full list, not just the first match.
        /// </summary>
        public List<Component2> FindAllComponentsByCode(AssemblyDoc assembly, string partCode)
        {
            var result = new List<Component2>();

            if (assembly == null || string.IsNullOrWhiteSpace(partCode))
                return result;

            object[] components = (object[])assembly.GetComponents(false); // false = all levels
            if (components == null)
                return result;

            foreach (object o in components)
            {
                Component2 comp = o as Component2;
                if (comp == null)
                    continue;

                string path = comp.GetPathName();
                if (string.IsNullOrEmpty(path))
                    continue;

                if (string.Equals(Path.GetFileNameWithoutExtension(path), partCode,
                        StringComparison.OrdinalIgnoreCase))
                    result.Add(comp);
            }

            return result;
        }

        /// <summary>
        /// Logs every coordinate system in the assembly (optionally filtered by name)
        /// together with the EXACT string SolidWorks uses to select it. Diagnostic only:
        /// lets us compare the coordinate names the Excel expects with what actually
        /// exists in the assembly.
        /// </summary>
        public void DumpCoordinateSystems(AssemblyDoc assembly, string filter = "MRC")
        {
            try
            {
                int found = 0;

                // Top-level coordinate systems of the assembly itself.
                found += DumpFeatures(((ModelDoc2)assembly).FirstFeature(), "(top)", filter);

                // Coordinate systems inside every component at every level.
                object[] comps = (object[])assembly.GetComponents(false);
                if (comps != null)
                {
                    foreach (object o in comps)
                    {
                        Component2 c = o as Component2;
                        if (c == null) continue;
                        found += DumpFeatures(c.FirstFeature(), c.Name2, filter);
                    }
                }

                LoggerService.Log("CoordDump", $"Total '{filter}' coordinate systems found: {found}");
            }
            catch (Exception ex)
            {
                LoggerService.Error("ComponentService", ex);
            }
        }

        private static int DumpFeatures(Feature feat, string owner, string filter)
        {
            int count = 0;

            while (feat != null)
            {
                if (feat.GetTypeName2() == "CoordSys")
                {
                    string fname = feat.Name;
                    if (string.IsNullOrEmpty(filter) ||
                        fname.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string selType;
                        string selName = feat.GetNameForSelection(out selType);
                        LoggerService.Log("CoordDump",
                            $"owner='{owner}' feature='{fname}' selectName='{selName}' type='{selType}'");
                        count++;
                    }
                }
                feat = feat.GetNextFeature();
            }

            return count;
        }

        public void FloatComponent(
    AssemblyDoc assembly,
    Component2 component)
        {
            if (assembly == null)
                throw new Exception("Assembly is null.");

            if (component == null)
                throw new Exception("Component is null.");

            ModelDoc2 model = (ModelDoc2)assembly;

            model.ClearSelection2(true);

            bool selected =
                component.Select4(
                    false,
                    null,
                    false);

            if (!selected)
                throw new Exception(
                    "Unable to select component.");

            assembly.UnfixComponent();

            model.ClearSelection2(true);
        }

        /// <summary>
        /// Hides a component in the assembly (same as right-click -> Hide). Used for the
        /// non-standard "swap-in" change parts: every vial's change part is inserted and
        /// mated to the single guide-plate mount, but only the first stays visible; the
        /// rest are hidden in place so the operator swaps them by show/hide. Hiding only
        /// affects visibility, not the mates - the part stays mounted.
        /// </summary>
        public void HideComponent(
            AssemblyDoc assembly,
            Component2 component)
        {
            if (assembly == null)
                throw new Exception("Assembly is null.");

            if (component == null)
                throw new Exception("Component is null.");

            ModelDoc2 model = (ModelDoc2)assembly;

            model.ClearSelection2(true);

            bool selected =
                component.Select4(
                    false,
                    null,
                    false);

            if (!selected)
                throw new Exception(
                    "Unable to select component to hide.");

            assembly.HideComponent();

            model.ClearSelection2(true);
        }
    }
}