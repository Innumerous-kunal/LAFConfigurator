# LAF section view proof of concept

Run on Windows x64 with SOLIDWORKS, default blank part, assembly and single-sheet drawing templates (A3 landscape recommended), and .NET SDK 10 or 11. If installed outside the usual folder, set SwDir to the directory containing both SOLIDWORKS interop DLLs. No PDM, existing project files or Excel installation required.

Double-click RunDemo.cmd and press Enter. The first run uses the CSV. Review LastRun.log beside the launcher and the unique folder printed under %LOCALAPPDATA%\LAF-Sections. A completed run writes generated parts, assembly, drawing, PDF and SectionMap.csv. A STOP indicates partial output. Save other work first. The demo temporarily disables the dimension value prompt and restores it on normal exit or handled failure.

| Mode | Inserted components | Expected visible labels |
|---|---|---|
| 1, CSV as shipped | Boss, bush, bracket | Boss A, bush B, bracket C |
| 2 | All | Boss A, block B, bush C, bracket D |
| 3 | Block and bracket | Block A, bracket B |
| 4 | Base only | None |
| 5 | No CAD session | Planning tests for all 16 combinations |

Edit SectionViewRules.csv in Excel. Retain the four stable IDs and their order. Use YES or NO, V for a vertical line through X, H for a horizontal line through Y. All coordinates are millimetres from the lower-left corner of a 500 × 220 × 12 mm plate. Avoid intersecting components, indistinguishable section lines and very close labels. Modes 2–4 override only the Include column. From this directory use `dotnet run -- 1011 --plan` for a dry run or `dotnet run -- 1011` for CAD. Bits follow CSV order.

## What to inspect

The demo creates a fresh master in memory on each run. It builds an assembly construction sketch with four equation-driven anchors and a fixed front view with four straight sections of the base. It changes the equations, reads the rebuilt points, inserts and fixes selected components at those points, then updates the same drawing. It hides unused views and assigns their cutting lines to an invisible layer. It frees the original labels before applying sequential labels. Only section views are moved. The layout uses actual view outlines plus clearance, tries the master scale first, then smaller common scales down to 25%. It stops if none fit.

Compare modes 2 and 3. Confirm in the drawing and PDF that only the selected arrows and labels remain, that each cut passes through the intended feature, that hatching is correct, and that labels clear borders and the title block. In mode 1 the vertical boss cut moves from X 70 to 90 and the horizontal bracket cut moves from Y 175 to 160. Compare SectionMap.csv against the PDF. The map reports the requested order coordinate even for hidden sections.

This is an isolated generator with a single primary view and a fixed-size base. It does not edit an existing customer drawing. Rerun after changing the CSV. The assembly equations drive the sketch. Component placement and line updates happen when the generator runs, with no background listener after generation. Planning tests use simulated outlines. Windows verification is required for native SOLIDWORKS calls, sheet formatting, labels and the exported PDF. Demo files are for review only.
