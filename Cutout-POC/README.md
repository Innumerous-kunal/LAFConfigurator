# Assembly-driven cutouts and drawing dimensions

Standalone C# experiment on the LAF reuse test branch. No PDM, Excel installation, configurator build or existing CAD files required.

## Run on Windows

1. Use x64 .NET SDK 10 or 11 and desktop SOLIDWORKS. Save unrelated work first. Set blank default part and assembly templates and a blank drawing template with no predefined views. The demo requests A3 for its new drawing and fits the view to the actual sheet size, including A4 and Letter. It leaves 45 mm below the lowest dimension for the sheet format. The original template is unchanged. Use millimetres. If the install is elsewhere, set SwDir to the folder containing both SolidWorks.Interop.sldworks.dll and SolidWorks.Interop.swconst.dll.
2. Double-click RunDemo.cmd. Enter 1 through 4. Enter alone chooses four. Watch SOLIDWORKS for any template prompts.
3. Inspect the new files under %LOCALAPPDATA%\LAF-Cutouts\Run_... and LastRun.log next to the launcher. A STOP means partial output. Only a final PASS indicates the CAD checks completed. A new run starts in a fresh directory.
4. For the three-cutout scenario, open the drawing and check 3X on both size dimensions and eight dimensions total. The first four dimensions are created and saved before adding the pattern. The other four are the position dimensions for cutouts 2 and 3. At four cutouts expect ten dimensions.

| ID | Centre (mm) | X clearance | Y clearance |
|---|---|---|---|
| 1 | 150, 120 | Left 90 | Bottom 80 |
| 2 | 400, 120 | Left 340 | Bottom 80 |
| 3 | 650, 120 | Right 390 | Bottom 80 |
| 4 | 950, 350 | Right 90 | Top 110 |

Edit Layout.csv with Excel to change the first N centre coordinates. Keep the header, sequential IDs, comma separator and decimal point. DrawingRules.csv controls first offset and spacing on paper. The panel is 1100 × 500 × 2 mm and each through cut is 120 × 80 mm. Left and bottom win ties. A single cut has no pattern or quantity prefix.

## How to check the links

In the assembly, inspect P1X, P1Y etc. The layout has one construction line per position. The seed uses its lower-left corner, so its two equation targets subtract half the cut size. Other endpoints drive centroid placement points in a separate sketch. All positions start 1 mm off target to test assembly control. The drawing uses projected edges and checks numeric values and dangling annotations. In a disposable four-cutout run change P4X from 950 to 940 mm and rebuild assembly, part and drawing. The right gap should change from 90 to 100 mm. Keep the assembly open while testing.

The test generates a fresh example of Smart Dimensions on the seed. It does not edit a supplied master, remove equations or reconcile previous runs. If a centre crosses the panel midpoint in a later manual edit, rerun the demo to choose a new datum. Review overlaps, extension lines and title block clearance manually. No automatic collision solver or manufacturing release is included.

## Layout tests without CAD

From this directory run `dotnet run -- --test` and `dotnet run -- 4 --plan`. These checks exercise input validation and nearest-edge calculations only. The project requires both interop DLLs at build time. CAD calls use typed SOLIDWORKS interfaces. Look for "Connected to SOLIDWORKS" with the revision in LastRun.log to verify startup on Windows.

## Dimensioning and tolerancing

The project reference is ASME Y14.5M-1994 as discussed in the supplied [Applied Geometrics training handout](https://members.marticonet.sk/jkuba/normy/ASME_Geometry_Dimension%20and%20Tolerances_Handouts.pdf) (especially pages 10–12). This presentation covers selected GD&T topics. Its worked examples do not establish tolerances for this panel.

The POC applies ANSI presentation and millimetres to the generated drawing only. The two cutout sizes carry a quantity prefix for repeated cuts. Each cutout is located from the nearest panel edges using ordinary linear dimensions. These edges are measurement origins only. They have no assigned datum letters.

The review note reserves the top of the sheet. PASS covers geometry and annotation checks only. Do not release the drawing. Confirm the template general tolerance block, cutout size limits, X/Y location limits, functional references and inspection requirements before production. The code rejects unexpected explicit dimension tolerances but cannot interpret an existing title block.

If positional or profile control is needed, define the controlled feature, functional datum references, zone, tolerance and any material condition first. Use corresponding basic dimensions for the controlled locations and remove any competing ± control for the same requirement. Never infer a datum scheme from the nearest edge or copy example tolerance values.

## Local dimension placement

The seed size labels sit by the first opening. Each clearance uses the same nearest panel edge as before. The requested text anchor is at most 12 mm along the measured span from the cutout on paper, or at the midpoint for short spans. The perpendicular offset starts at FirstOffset and increases by LaneSpacing only when needed. Both sides are considered. The planner accounts for future openings before creating the seed drawing. It can revise earlier choices and stops if it cannot find a layout within its search budget.

The planner estimates aligned label sizes and checks dimension lines, openings, margins and neighbouring labels. Review the rendered text, arrows, extension lines and border in SOLIDWORKS. Template fonts, horizontal text overrides and automatic adjustments can change actual clearances. The log reports requested sheet positions in mm.
