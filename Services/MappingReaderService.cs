using ClosedXML.Excel;
using LAFConfigurator.Models;
using System.Collections.Generic;
using System.Linq;
using LAFConfigurator.Services.Infrastructure;

namespace LAFConfigurator.Services
{
    public class MappingReaderService
    {
        public List<PartMappingModel> ReadMappings(
            string excelPath)
        {
            LoggerService.Log("MappingReaderService", "Reading mappings from: " + excelPath);
            var mappings =
                new List<PartMappingModel>();

            using (var workbook =
                new XLWorkbook(excelPath))
            {
                var sheet =
                    workbook.Worksheet("PartMapping");

                foreach (var row in sheet
                    .RowsUsed()
                    .Skip(1))
                {
                    mappings.Add(
                        new PartMappingModel
                        {
                            Model =
                                row.Cell(1).GetString(),

                            VialSize =
                                row.Cell(2).GetString(),

                            ComponentName =
                                row.Cell(3).GetString(),

                            ReplacementPart =
                                row.Cell(4).GetString()
                        });
                }
            }

            return mappings;
        }
    }
}