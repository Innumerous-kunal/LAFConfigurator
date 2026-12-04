using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace LAFConfigurator.Services.Reporting
{
    /// <summary>
    /// Writes the Work Order Summary PDF for a run: the branded header band, the machine
    /// specification table, and one row per vial in the change-parts table. Laid out to match
    /// the "Work order summary template.docx" - US Letter portrait, tables 7.6" wide and
    /// centred, so they sit slightly inside the page edges the way the template does.
    /// </summary>
    public class WorkOrderSummaryPdf
    {
        // US Letter in points, matching the template's 12240 x 15840 dxa page.
        private const double PageWidth = 612;
        private const double PageHeight = 792;

        // The template's tables are 10950 dxa (7.604") and centred on the page.
        private const double TableWidth = 547.4;
        private const double LeftMargin = (PageWidth - TableWidth) / 2;
        private const double TopMargin = 40;
        private const double BottomMargin = 45;

        private const double CellPadding = 3;

        // The template's section bars: fill 6D9EEB with white text (w:shd fill="6d9eeb",
        // w:color val="ffffff"). Nothing else in the document is shaded.
        private static readonly XColor SectionFill = XColor.FromArgb(0x6D, 0x9E, 0xEB);

        // Sizes are the template's, halved from its half-point w:sz values:
        // header band 28 -> 14pt, specification table 24 -> 12pt, change parts 18 -> 9pt,
        // and "Present in WO" alone 16 -> 8pt. Arial throughout (w:docDefaults).
        private XFont _title;      // 14pt - header band
        private XFont _spec;       // 12pt - specification table and the section bars
        private XFont _small;      // 9pt  - change parts table
        private XFont _tiny;       // 8pt  - the "Present in WO" heading only

        private PdfDocument _document;
        private PdfPage _page;
        private XGraphics _gfx;
        private double _y;

        // PdfSharp does not embed image bytes at DrawImage time - it does that when the document
        // is saved. So the logo's XImage and the stream behind it have to stay alive until after
        // Save(), which is why they are fields rather than locals in a using block.
        private MemoryStream _logoStream;
        private XImage _logoImage;

        /// <summary>
        /// Renders the summary to <paramref name="filePath"/> and returns that path.
        /// </summary>
        public string Write(
            string filePath,
            MachineConfiguration config,
            List<VialSelectionModel> vials,
            string generatedBy)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Work order summary: no output file given.");

            Directory.CreateDirectory(Path.GetDirectoryName(filePath));

            _title = new XFont("Arial", 14, XFontStyleEx.Regular);
            _spec = new XFont("Arial", 12, XFontStyleEx.Regular);
            _small = new XFont("Arial", 9, XFontStyleEx.Regular);
            _tiny = new XFont("Arial", 8, XFontStyleEx.Regular);

            _document = new PdfDocument();
            _document.Info.Title = "Work Order Summary " + Text(config?.WorkOrderNumber);

            try
            {
                NewPage();

                DrawHeaderBand(config);

                _y += 14;

                DrawSpecificationTable(config, generatedBy);

                _y += 14;

                DrawChangePartsTable(vials);

                DrawMachineRemarks(config);

                _document.Save(filePath);
            }
            finally
            {
                if (_gfx != null) { _gfx.Dispose(); _gfx = null; }
                if (_logoImage != null) { _logoImage.Dispose(); _logoImage = null; }
                if (_logoStream != null) { _logoStream.Dispose(); _logoStream = null; }

                _document.Dispose();
                _document = null;
            }

            return filePath;
        }

        //--------------------------------------------------------------
        // Page handling
        //--------------------------------------------------------------

        private void NewPage()
        {
            if (_gfx != null)
                _gfx.Dispose();

            _page = _document.AddPage();
            _page.Width = XUnit.FromPoint(PageWidth);
            _page.Height = XUnit.FromPoint(PageHeight);

            _gfx = XGraphics.FromPdfPage(_page);
            _y = TopMargin;
        }     
        /// <summary>True when a row of the given height would run off the current page.</summary>
        private bool NeedsNewPage(double rowHeight)
        {
            return _y + rowHeight > PageHeight - BottomMargin;
        }

        //--------------------------------------------------------------
        // Header band: logo | title | work order number
        //--------------------------------------------------------------

        private void DrawHeaderBand(MachineConfiguration config)
        {
            // The template's three header cells: 3240 / 4890 / 2820 dxa.
            double logoWidth = TableWidth * 0.2959;
            double titleWidth = TableWidth * 0.4466;
            double numberWidth = TableWidth - logoWidth - titleWidth;

            const double height = 52;

            double x = LeftMargin;

            DrawCellBorder(x, _y, logoWidth, height);
            DrawLogo(x, _y, logoWidth, height);
            x += logoWidth;

            DrawCellBorder(x, _y, titleWidth, height);
            DrawWrapped("WORK ORDER SUMMARY", _title, x, _y, titleWidth, height,
                XStringFormats.TopCenter, true, XBrushes.Black);
            x += titleWidth;

            DrawCellBorder(x, _y, numberWidth, height);
            DrawWrapped(Text(config?.WorkOrderNumber), _title, x, _y, numberWidth, height,
                XStringFormats.TopCenter, true, XBrushes.Black);

            _y += height;
        }

        /// <summary>
        /// Draws the company logo, scaled to fit its cell. The Assets are WPF Resources compiled
        /// into the assembly rather than files beside the exe, so it is read through a pack URI.
        /// A logo that cannot be loaded is not worth failing the report for - the cell is left
        /// with the company name instead.
        /// </summary>
        private void DrawLogo(double x, double y, double width, double height)
        {
            try
            {
                // Touching PackUriHelper registers the "pack:" URI scheme. WPF normally does
                // this when Application starts, but relying on that ordering is what produces
                // the cryptic "Invalid URI: Invalid port specified" - the scheme is unknown, so
                // the ",,," authority is parsed as a port. One read makes it deterministic.
                if (!UriParser.IsKnownScheme("pack"))
                {
                    var _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
                }

                var uri = new Uri("pack://application:,,,/Assets/NKP_Logo.png");

                System.Windows.Resources.StreamResourceInfo info =
                    System.Windows.Application.GetResourceStream(uri);

                if (info == null || info.Stream == null)
                    throw new FileNotFoundException("Logo resource not found.");

                _logoStream = new MemoryStream();

                using (Stream source = info.Stream)
                    source.CopyTo(_logoStream);

                _logoStream.Position = 0;

                _logoImage = XImage.FromStream(_logoStream);

                // The logo PNG has a transparent background, which PdfSharp's GDI build can
                // flatten to BLACK. Paint the cell white first so the worst case is a white
                // box rather than a black one.
                _gfx.DrawRectangle(XBrushes.White, x + 1, y + 1, width - 2, height - 2);

                // Fit inside the cell, keeping the aspect ratio.
                double scale = Math.Min(
                    (width - 2 * CellPadding) / _logoImage.PixelWidth,
                    (height - 2 * CellPadding) / _logoImage.PixelHeight);

                double drawWidth = _logoImage.PixelWidth * scale;
                double drawHeight = _logoImage.PixelHeight * scale;

                _gfx.DrawImage(
                    _logoImage,
                    x + (width - drawWidth) / 2,
                    y + (height - drawHeight) / 2,
                    drawWidth,
                    drawHeight);
            }
            catch (Exception ex)
            {
                LoggerService.Warning("WorkOrderSummary",
                    "Could not draw the logo on the summary (continuing without it): " + ex.Message);

                DrawWrapped("NKP", _title, x, y, width, height, XStringFormats.TopCenter, true,
                    XBrushes.Black);
            }
        }

        //--------------------------------------------------------------
        // Specification table
        //--------------------------------------------------------------

        private void DrawSpecificationTable(MachineConfiguration config, string generatedBy)
        {
            // The template's two columns: 3045 / 7965 dxa of an 11010 dxa table, i.e. 27.66%.
            double labelWidth = TableWidth * 0.2766;
            double valueWidth = TableWidth - labelWidth;

            DrawSpecSection("Order Detail", "Value", labelWidth, valueWidth);
            DrawSpecRow("User name", generatedBy, labelWidth, valueWidth);
            DrawSpecRow("Date", DateTime.Now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                labelWidth, valueWidth);
            DrawSpecRow("Work Order Number", Text(config?.WorkOrderNumber), labelWidth, valueWidth);

            DrawSpecSection("Machine Specifications", "Value", labelWidth, valueWidth);
            DrawSpecRow("Machine", Text(config?.Machine), labelWidth, valueWidth);
            DrawSpecRow("Model", Text(config?.Model), labelWidth, valueWidth);
            DrawSpecRow("Production direction", Text(config?.ProductionDirection), labelWidth, valueWidth);
            DrawSpecRow("Vial Infeed Mechanism", Text(config?.InfeedMechanism), labelWidth, valueWidth);
            DrawSpecRow("Number of Tanks", (config?.TankCount ?? 0).ToString(CultureInfo.InvariantCulture),
                labelWidth, valueWidth);
            DrawSpecRow("Transportation Height", TransportHeight(config), labelWidth, valueWidth);
            DrawSpecRow("Ceiling Height", WithUnit(config?.CeilingHeight, "mm"), labelWidth, valueWidth);
            DrawSpecRow("Machine Control Unit", Text(config?.ControlUnit), labelWidth, valueWidth);
            DrawSpecRow("Exhaust valve type", Text(config?.ExhaustValveType), labelWidth, valueWidth);
            DrawSpecRow("Exhaust pre-filter", YesNo(config?.ExhaustBlowerFilter), labelWidth, valueWidth);
            DrawSpecRow("3rd wash type", Text(config?.ThirdWashCycle), labelWidth, valueWidth);
            DrawSpecRow("Wash filter size for (RW,PW,WFI,CA)", FilterSizes(config), labelWidth, valueWidth);
            DrawSpecRow("Filter housing make", Text(config?.FilterHousingMake), labelWidth, valueWidth);
            DrawSpecRow("Utilities diaphragm valve make", Text(config?.UtilityValveMake), labelWidth, valueWidth);
        }

        /// <summary>A blue section bar with white text, as the template shades its two.</summary>
        private void DrawSpecSection(string left, string right, double labelWidth, double valueWidth)
        {
            double height = RowHeight(new[] { left, right }, new[] { labelWidth, valueWidth }, _spec);

            if (NeedsNewPage(height))
                NewPage();

            DrawCell(left, _spec, LeftMargin, _y, labelWidth, height, XStringFormats.TopLeft,
                SectionFill, XBrushes.White);
            DrawCell(right, _spec, LeftMargin + labelWidth, _y, valueWidth, height,
                XStringFormats.TopLeft, SectionFill, XBrushes.White);

            _y += height;
        }

        private void DrawSpecRow(string label, string value, double labelWidth, double valueWidth)
        {
            double height = RowHeight(new[] { label, value }, new[] { labelWidth, valueWidth }, _spec);

            if (NeedsNewPage(height))
                NewPage();

            DrawCell(label, _spec, LeftMargin, _y, labelWidth, height, XStringFormats.TopLeft, null);
            DrawCell(value, _spec, LeftMargin + labelWidth, _y, valueWidth, height,
                XStringFormats.TopLeft, null);

            _y += height;
        }

        //--------------------------------------------------------------
        // Change parts table
        //--------------------------------------------------------------

        // Exactly the template's headings, punctuation included.
        private static readonly string[] ChangePartHeaders =
        {
            "Sr", "SC number", "Category", "Type", "Vial size", "Sample/Trial", "Present in WO",
            "Body dia (D) mm", "Neck dia (d2)mm", "Total height (h1)mm",
            "Shoulder height (h2)mm", "Remarks"
        };

        // The template's 12 column widths (480, 885, 1065, 930, 825, 825, 825, 630, 675, 795,
        // 1050, 1890 dxa of a 10875 dxa table), scaled to TableWidth so the proportions are the
        // template's and the table still lines up with the two above it.
        private static readonly double[] ChangePartWidths = ScaleToTableWidth(
            new double[] { 480, 885, 1065, 930, 825, 825, 825, 630, 675, 795, 1050, 1890 });

        // The template centres from Sample/Trial rightwards and leaves the first five columns
        // left-aligned.
        private const int FirstCentredColumn = 5;

        private static double[] ScaleToTableWidth(double[] dxa)
        {
            double total = dxa.Sum();
            var points = new double[dxa.Length];

            for (int i = 0; i < dxa.Length; i++)
                points[i] = dxa[i] / total * TableWidth;

            return points;
        }

        private void DrawChangePartsTable(List<VialSelectionModel> vials)
        {
            double titleHeight = RowHeight(new[] { "Change parts specifications" },
                new[] { TableWidth }, _spec);

            if (NeedsNewPage(titleHeight))
                NewPage();

            // Blue bar, white text, spanning all 12 columns - the template's first row.
            DrawCell("Change parts specifications", _spec, LeftMargin, _y, TableWidth, titleHeight,
                XStringFormats.TopLeft, SectionFill, XBrushes.White);

            _y += titleHeight;

            DrawChangePartHeaderRow();

            var rows = (vials ?? new List<VialSelectionModel>())
                .Where(v => v != null)
                .ToList();

            if (rows.Count == 0)
            {
                double emptyHeight = RowHeight(new[] { "No change parts selected." },
                    new[] { TableWidth }, _small);

                DrawCell("No change parts selected.", _small, LeftMargin, _y, TableWidth, emptyHeight,
                    XStringFormats.TopCenter, null);

                _y += emptyHeight;
                return;
            }

            int sr = 1;

            foreach (VialSelectionModel vial in rows)
            {
                string[] cells =
                {
                    sr.ToString(CultureInfo.InvariantCulture),
                    Text(vial.SCNumber),
                    vial.IsStandardVial ? "STD" : "NON-STD",
                    Text(vial.Type),
                    Text(vial.Size),
                    Text(vial.SampleTrial),
                    Text(vial.PresentInWO),
                    Number(vial.BodyDia),
                    Number(vial.NeckDia),
                    Number(vial.TotalHeight),
                    Number(vial.ShoulderHeight),
                    Text(vial.Remarks)
                };

                double height = RowHeight(cells, ChangePartWidths, _small);

                if (NeedsNewPage(height))
                {
                    NewPage();
                    DrawChangePartHeaderRow();
                }

                double x = LeftMargin;

                for (int i = 0; i < cells.Length; i++)
                {
                    DrawCell(cells[i], _small, x, _y, ChangePartWidths[i], height,
                        i < FirstCentredColumn ? XStringFormats.TopLeft : XStringFormats.TopCenter,
                        null);

                    x += ChangePartWidths[i];
                }

                _y += height;
                sr++;
            }
        }

        /// <summary>
        /// The column headings. Unshaded and in the same 9pt regular as the data, exactly as the
        /// template has them - only "Present in WO" is a size smaller so it fits its column.
        /// </summary>
        private void DrawChangePartHeaderRow()
        {
            var fonts = new XFont[ChangePartHeaders.Length];

            for (int i = 0; i < fonts.Length; i++)
                fonts[i] = ChangePartHeaders[i] == "Present in WO" ? _tiny : _small;

            double height = 0;

            for (int i = 0; i < ChangePartHeaders.Length; i++)
            {
                double cellHeight = RowHeight(
                    new[] { ChangePartHeaders[i] }, new[] { ChangePartWidths[i] }, fonts[i]);

                if (cellHeight > height)
                    height = cellHeight;
            }

            if (NeedsNewPage(height))
                NewPage();

            double x = LeftMargin;

            for (int i = 0; i < ChangePartHeaders.Length; i++)
            {
                DrawCell(ChangePartHeaders[i], fonts[i], x, _y, ChangePartWidths[i], height,
                    XStringFormats.TopLeft, null);

                x += ChangePartWidths[i];
            }

            _y += height;
        }

        /// <summary>
        /// Machine remarks, in the template's own style, appended ONLY when the operator typed
        /// some. The template has no such block, so with no remarks the document is exactly the
        /// template: header band, specification table, change parts table, nothing else.
        /// </summary>
        private void DrawMachineRemarks(MachineConfiguration config)
        {
            string remarks = Text(config?.MachineRemarks);

            if (remarks.Length == 0)
                return;

            _y += 14;

            double labelHeight = RowHeight(new[] { "Remarks (Machine)" }, new[] { TableWidth }, _spec);
            double bodyHeight = RowHeight(new[] { remarks }, new[] { TableWidth }, _spec);

            if (NeedsNewPage(labelHeight + bodyHeight))
                NewPage();

            DrawCell("Remarks (Machine)", _spec, LeftMargin, _y, TableWidth, labelHeight,
                XStringFormats.TopLeft, SectionFill, XBrushes.White);
            _y += labelHeight;

            DrawCell(remarks, _spec, LeftMargin, _y, TableWidth, bodyHeight,
                XStringFormats.TopLeft, null);
            _y += bodyHeight;
        }

        //--------------------------------------------------------------
        // Cell drawing + word wrapping
        //--------------------------------------------------------------

        /// <summary>
        /// The height a row needs: the tallest of its cells once each is wrapped to its own
        /// column width. Computed before drawing so every cell in the row shares one border box.
        /// </summary>
        private double RowHeight(string[] texts, double[] widths, XFont font)
        {
            double lineHeight = font.GetHeight();
            int maxLines = 1;

            for (int i = 0; i < texts.Length; i++)
            {
                int lines = WrapLines(texts[i], font, widths[i] - 2 * CellPadding).Count;

                if (lines > maxLines)
                    maxLines = lines;
            }

            return maxLines * lineHeight + 2 * CellPadding;
        }

        private void DrawCell(
            string text, XFont font, double x, double y, double width, double height,
            XStringFormat alignment, XColor? fill, XBrush textBrush = null)
        {
            if (fill.HasValue)
                _gfx.DrawRectangle(new XSolidBrush(fill.Value), x, y, width, height);

            DrawCellBorder(x, y, width, height);
            DrawWrapped(text, font, x, y, width, height, alignment, false,
                textBrush ?? XBrushes.Black);
        }

        private void DrawCellBorder(double x, double y, double width, double height)
        {
            _gfx.DrawRectangle(XPens.Black, x, y, width, height);
        }

        /// <summary>
        /// Draws text wrapped to the cell width. Vertically centred when <paramref name="center"/>
        /// is set (the header band), otherwise top-aligned like a table cell.
        /// </summary>
        private void DrawWrapped(
            string text, XFont font, double x, double y, double width, double height,
            XStringFormat alignment, bool center, XBrush brush)
        {
            List<string> lines = WrapLines(text, font, width - 2 * CellPadding);

            if (lines.Count == 0)
                return;

            double lineHeight = font.GetHeight();
            double textHeight = lines.Count * lineHeight;

            double top = center
                ? y + (height - textHeight) / 2
                : y + CellPadding;

            for (int i = 0; i < lines.Count; i++)
            {
                var rect = new XRect(
                    x + CellPadding,
                    top + i * lineHeight,
                    width - 2 * CellPadding,
                    lineHeight);

                _gfx.DrawString(lines[i], font, brush, rect, alignment);
            }
        }

        /// <summary>
        /// Greedy word wrap. Own implementation rather than XTextFormatter because the row
        /// height has to be known BEFORE anything is drawn - the whole row's border box depends
        /// on it - and the formatter does not report the height it will use.
        /// </summary>
        private List<string> WrapLines(string text, XFont font, double maxWidth)
        {
            var lines = new List<string>();

            if (string.IsNullOrEmpty(text) || maxWidth <= 0)
                return lines;

            foreach (string paragraph in text.Split('\n'))
            {
                string[] words = paragraph.Replace("\r", string.Empty)
                    .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

                if (words.Length == 0)
                {
                    lines.Add(string.Empty);
                    continue;
                }

                string current = string.Empty;

                foreach (string word in words)
                {
                    string candidate = current.Length == 0 ? word : current + " " + word;

                    if (_gfx.MeasureString(candidate, font).Width <= maxWidth)
                    {
                        current = candidate;
                        continue;
                    }

                    if (current.Length > 0)
                    {
                        lines.Add(current);
                        current = string.Empty;
                    }

                    // A single word wider than its column ("Sample/Trial" in a 41pt column) has
                    // no space to break at, so it is split by CHARACTER. Without this it is
                    // drawn overflowing into the next cell instead of wrapping.
                    current = AddBrokenWord(word, font, maxWidth, lines);
                }

                lines.Add(current);
            }

            return lines;
        }

        /// <summary>
        /// Adds full lines of <paramref name="word"/> broken at character boundaries and returns
        /// the remainder, which the caller carries on filling. A word that already fits comes
        /// straight back.
        /// </summary>
        private string AddBrokenWord(string word, XFont font, double maxWidth, List<string> lines)
        {
            string rest = word;

            while (_gfx.MeasureString(rest, font).Width > maxWidth && rest.Length > 1)
            {
                int take = rest.Length - 1;

                while (take > 1 &&
                       _gfx.MeasureString(rest.Substring(0, take), font).Width > maxWidth)
                    take--;

                lines.Add(rest.Substring(0, take));
                rest = rest.Substring(take);
            }

            return rest;
        }

        //--------------------------------------------------------------
        // Value formatting - kept identical in spirit to the database writer
        //--------------------------------------------------------------

        private static string TransportHeight(MachineConfiguration config)
        {
            string height = Text(config?.TransportHeight);

            if (height.Length == 0)
                return string.Empty;

            return height == "920" ? "920mm (Standard)" : height + "mm";
        }

        private static string WithUnit(string value, string unit)
        {
            string text = Text(value);

            return text.Length == 0 ? string.Empty : text + unit;
        }

        private static string FilterSizes(MachineConfiguration config)
        {
            if (config == null)
                return string.Empty;

            string rw = MicronValue(config.RWFilter);
            string pw = MicronValue(config.PWFilter);
            string wfi = MicronValue(config.WFIFilter);
            string ca = MicronValue(config.CompressedAirFilter);

            if (rw.Length == 0 && pw.Length == 0 && wfi.Length == 0 && ca.Length == 0)
                return string.Empty;

            return "(" + rw + "," + pw + "," + wfi + "," + ca + ")";
        }

        private static string MicronValue(string filter)
        {
            string value = Text(filter);

            int micron = value.IndexOf("micron", StringComparison.OrdinalIgnoreCase);

            return micron >= 0 ? value.Substring(0, micron).Trim() : value;
        }

        private static string YesNo(bool? value)
        {
            return value.HasValue ? (value.Value ? "Yes" : "No") : string.Empty;
        }

        private static string Number(double? value)
        {
            return value.HasValue
                ? value.Value.ToString("0.##", CultureInfo.InvariantCulture)
                : string.Empty;
        }

        private static string Text(string value)
        {
            return (value ?? string.Empty).Trim();
        }
    }
}
