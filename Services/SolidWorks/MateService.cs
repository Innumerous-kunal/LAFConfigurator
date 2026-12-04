using LAFConfigurator.Services.Infrastructure;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;

namespace LAFConfigurator.Services
{
    /// <summary>
    /// Thrown when a coordinate system named in the Excel sheet cannot be selected in
    /// SolidWorks (missing coordinate or wrong component). Carries the exact selection
    /// string that failed so the engine can log a precise, actionable message.
    /// </summary>
    public class CoordinateSelectException : Exception
    {
        public CoordinateSelectException(string message) : base(message) { }
    }

    public class MateService
    {
        private readonly SldWorks _swApp;

        public MateService(SldWorks swApp)
        {
            _swApp = swApp ;
        }

        /// <summary>
        /// Coincident-mates two coordinate systems where EITHER side may be the top
        /// assembly (pass component == null) or any component in the tree. This is the
        /// general form used by the module engine; the parent is not assumed to be the
        /// master. Throws CoordinateSelectException naming the side that failed.
        /// </summary>
        public void CreateCoordinateMate(
            AssemblyDoc assembly,
            Component2 parentComponent,
            string parentCoordinate,
            Component2 childComponent,
            string childCoordinate)
        {
            if (assembly == null)
                throw new Exception("Assembly is null.");
            if (childComponent == null)
                throw new Exception("Child component is null.");
            if (string.IsNullOrWhiteSpace(parentCoordinate))
                throw new Exception("Parent coordinate name is empty.");
            if (string.IsNullOrWhiteSpace(childCoordinate))
                throw new Exception("Child coordinate name is empty.");

            ModelDoc2 model = (ModelDoc2)assembly;
            model.ClearSelection2(true);

            string top = System.IO.Path.GetFileNameWithoutExtension(model.GetTitle());

            string usedParent;
            if (!TrySelectCoordinate(model, parentCoordinate, parentComponent, top, false, out usedParent))
                throw new CoordinateSelectException("parent coordinate not selectable: " + usedParent);

            string usedChild;
            if (!TrySelectCoordinate(model, childCoordinate, childComponent, top, true, out usedChild))
                throw new CoordinateSelectException("child coordinate not selectable: " + usedChild);

            // Use a COORDINATE mate (not coincident): it aligns the two coordinate
            // systems' origins AND axes. This is the mate whose "Align axes" option is
            // ticked. Both coordinate systems are already selected above.
            int errorStatus = 0;

            Feature mate =
                (Feature)assembly.AddMate5(
                    (int)swMateType_e.swMateCOORDINATE,
                    (int)swMateAlign_e.swMateAlignALIGNED,
                    false,      // Flip
                    0, 0, 0,    // Distance, upper limit, lower limit
                    0, 0,       // Gear ratio numerator, denominator
                    0, 0, 0,    // Angle, upper limit, lower limit
                    false,      // ForPositioningOnly
                    false,      // LockRotation
                    0,          // WidthMateOption
                    out errorStatus);

            model.ClearSelection2(true);

            if (mate == null)
                throw new Exception(
                    $"Coordinate mate failed (AddMate5 ErrorStatus={errorStatus}) for {usedParent} <-> {usedChild}");
        }

        /// <summary>
        /// Selects a coordinate system, trying the component-qualified name first
        /// (Coord@Component@Top) and then the bare top-level name (Coord). The bare
        /// fallback covers the master's own reference coordinates, which live at the top
        /// of a merged master assembly rather than inside the sub-component the Excel
        /// names as their owner. Reports (via usedName) what was tried.
        /// </summary>
        private static bool TrySelectCoordinate(
            ModelDoc2 model,
            string coordinate,
            Component2 component,
            string topAssembly,
            bool append,
            out string usedName)
        {
            // A lightweight component has no loaded model, so its coordinate feature is
            // invisible and unselectable. Force it fully resolved on demand FIRST - this is
            // what keeps a deep master mate parent (e.g. the HMI mount 000572_INN) selectable
            // even when the assembly-wide lightweight resolve did nothing (SW opened the
            // master lightweight, or a "resolve lightweight = never" setting made it a no-op).
            EnsureResolved(component);

            // Primary: pull the coordinate feature straight from the component and
            // select it. Works at any nesting depth and sidesteps SelectByID2 name-string
            // formatting entirely. If Select2 does not take, use the EXACT selection name
            // SolidWorks reports for the feature.
            if (component != null)
            {
                try
                {
                    Feature feat = component.FeatureByName(coordinate);
                    if (feat != null)
                    {
                        if (feat.Select2(append, 1))
                        {
                            usedName = coordinate + "@" + component.Name2 + " (FeatureByName/Select2)";
                            return true;
                        }

                        string selType;
                        string exact = feat.GetNameForSelection(out selType);
                        if (!string.IsNullOrEmpty(exact) &&
                            model.Extension.SelectByID2(exact, "COORDSYS", 0, 0, 0, append, 1, null, 0))
                        {
                            usedName = exact;
                            return true;
                        }
                    }
                }
                catch
                {
                    // fall through to SelectByID2 attempts
                }
            }

            var candidates = new System.Collections.Generic.List<string>();

            if (component != null)
            {
                string name2 = component.Name2 ?? string.Empty;

                // Component2.Name2 is "Parent-1/Child-1" (top-down, slash-separated).
                // SelectByID2 wants "Child-1@Parent-1@Top" (leaf first, up to the top,
                // '@'-separated). Reverse the path and join with '@'.
                string[] parts = name2.Split('/');
                System.Array.Reverse(parts);
                candidates.Add(coordinate + "@" + string.Join("@", parts) + "@" + topAssembly);

                // Fallback: the raw Name2 form, in case a version accepts it.
                candidates.Add(coordinate + "@" + name2 + "@" + topAssembly);
            }

            // Fallback: bare coordinate at the top level of the working assembly.
            candidates.Add(coordinate);

            foreach (string name in candidates)
            {
                if (model.Extension.SelectByID2(name, "COORDSYS", 0, 0, 0, append, 1, null, 0))
                {
                    usedName = name;
                    return true;
                }
            }

            usedName = component != null
                ? $"{coordinate} (tried nested '@{string.Join("@", ReverseSplit(component.Name2))}@{topAssembly}', raw Name2, and bare)"
                : coordinate;

            // Say WHAT the component actually has, so a failure names the cause (wrong case,
            // different name, or none at all) without opening the part by hand.
            if (component != null)
                LoggerService.Warning("MateService",
                    $"Coordinate '{coordinate}' NOT found on '{component.Name2}'. Coordinate systems it " +
                    $"DOES have: {ListComponentCoordSystems(component)}. (If the wanted name is there but " +
                    "differs only in CASE, that is the bug; if it is not there, the part or the sheet's " +
                    "child-coordinate column is wrong.)");

            return false;
        }

        /// <summary>Comma-separated names of every coordinate-system feature on a component's part
        /// (for diagnosing a 'coordinate not selectable' failure). Best-effort.</summary>
        private static string ListComponentCoordSystems(Component2 component)
        {
            try
            {
                var model = component?.GetModelDoc2() as ModelDoc2;
                if (model == null)
                    return "(component model not loaded)";

                var names = new System.Collections.Generic.List<string>();
                Feature feat = model.FirstFeature() as Feature;
                while (feat != null)
                {
                    string type = feat.GetTypeName2();
                    if (string.Equals(type, "CoordSys", StringComparison.OrdinalIgnoreCase))
                        names.Add(feat.Name);
                    feat = feat.GetNextFeature() as Feature;
                }

                return names.Count == 0 ? "(NONE)" : string.Join(", ", names);
            }
            catch (Exception ex)
            {
                return "(could not list: " + ex.Message + ")";
            }
        }

        private static string[] ReverseSplit(string name2)
        {
            string[] parts = (name2 ?? string.Empty).Split('/');
            System.Array.Reverse(parts);
            return parts;
        }

        /// <summary>
        /// Ensures a mate component's model is loaded before we try to read a coordinate
        /// feature off it. A lightweight (or suppressed) component returns no ModelDoc2, so
        /// FeatureByName is null and its coordinate systems will not select - which is exactly
        /// how a deep master parent fails when the assembly-wide lightweight resolve was a
        /// no-op. Forcing just this one component fully resolved (the same call the change-part
        /// feature code uses) fixes it on demand and is far cheaper than resolving the whole
        /// 1800+ component master. Best-effort: never throws - if it will not resolve, the
        /// selection attempts below fail as before and the caller logs the exact coordinate.
        /// </summary>
        private static void EnsureResolved(Component2 component)
        {
            if (component == null)
                return;

            try
            {
                // Already has a loaded model => resolved => nothing to do (cheap no-op for the
                // freshly-inserted children, which are always resolved). Stays silent so it
                // does not add a line per mate.
                if (component.GetModelDoc2() is ModelDoc2)
                    return;

                string name = component.Name2 ?? "(unknown)";

                component.SetSuppression2(
                    (int)swComponentSuppressionState_e.swComponentFullyResolved);

                bool nowLoaded = component.GetModelDoc2() is ModelDoc2;

                if (nowLoaded)
                    LoggerService.Log("MateService",
                        $"ON-DEMAND RESOLVE: mate component '{name}' was LIGHTWEIGHT; force-resolved it so its " +
                        "coordinate systems are selectable (the assembly-wide lightweight resolve had not loaded it).");
                else
                    LoggerService.Warning("MateService",
                        $"ON-DEMAND RESOLVE: mate component '{name}' was lightweight and did NOT fully resolve; its " +
                        "coordinate may still not select. Set SW 'Resolve lightweight components' = Always and re-check the master.");
            }
            catch (Exception ex)
            {
                // best-effort resolve
                LoggerService.Debug("MateService",
                    "ON-DEMAND RESOLVE: could not resolve a mate component on demand: " + ex.Message);
            }
        }

        public void CreateCoordinateSystemMate(
            AssemblyDoc assembly,
            Component2 childComponent,
            string parentCoordinateSystem,
            string childCoordinateSystem)
        {
            if (assembly == null)
                throw new Exception("Assembly is null.");

            if (childComponent == null)
                throw new Exception("Child component is null.");

            if (string.IsNullOrWhiteSpace(parentCoordinateSystem))
                throw new Exception("Parent coordinate system is empty.");

            if (string.IsNullOrWhiteSpace(childCoordinateSystem))
                throw new Exception("Child coordinate system is empty.");

            ModelDoc2 model = (ModelDoc2)assembly;

            model.ClearSelection2(true);

            string topAssembly =
                System.IO.Path.GetFileNameWithoutExtension(
                    model.GetTitle());

            //-------------------------------------------------------
            // Parent Coordinate System
            //-------------------------------------------------------

            bool sel1 =
                model.Extension.SelectByID2(
                    parentCoordinateSystem,
                    "COORDSYS",
                    0,
                    0,
                    0,
                    false,
                    1,
                    null,
                    0);

            if (!sel1)
            {
                throw new Exception(
                    "Unable to select parent coordinate system : "
                    + parentCoordinateSystem);
            }

            //-------------------------------------------------------
            // Child Coordinate System
            //-------------------------------------------------------

            string childSelectionName =
                childCoordinateSystem +
                "@" +
                childComponent.Name2 +
                "@" +
                topAssembly;

            bool sel2 =
                model.Extension.SelectByID2(
                    childSelectionName,
                    "COORDSYS",
                    0,
                    0,
                    0,
                    true,
                    1,
                    null,
                    0);

            if (!sel2)
            {
                throw new Exception(
                    "Unable to select child coordinate system : "
                    + childSelectionName);
            }

            //-------------------------------------------------------
            // Selected Entities
            //-------------------------------------------------------

            SelectionMgr selectionMgr =
                (SelectionMgr)model.SelectionManager;

            IEntity entity1 =
                (IEntity)selectionMgr.GetSelectedObject6(1, -1);

            IEntity entity2 =
                (IEntity)selectionMgr.GetSelectedObject6(2, -1);

            //-------------------------------------------------------
            // Mate
            //-------------------------------------------------------

            CoincidentMateFeatureData mateData =
                (CoincidentMateFeatureData)
                assembly.CreateMateData(
                    (int)swMateType_e.swMateCOINCIDENT);

            mateData.MateAlignment =
                (int)swMateAlign_e.swMateAlignALIGNED;

            mateData.EntitiesToMate =
                new object[]
                {
                    entity1,
                    entity2
                };

            Feature mate =
                (Feature)assembly.CreateMate(
                    mateData);

            if (mate == null)
            {
                throw new Exception(
                    "Failed to create coordinate system mate.");
            }

            model.ClearSelection2(true);
        }
    }
}