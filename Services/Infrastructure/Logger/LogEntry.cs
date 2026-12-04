using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LAFConfigurator.Services.Infrastructure
{
   
    public class LogEntry
    {
        public DateTime Time { get; set; }

        public LogLevel Level { get; set; }

        public string Module { get; set; }

        public string Message { get; set; }
    }
}
