using System;

namespace LAFConfigurator.Services
{
    public class GenerationResult
    {
        public bool Success { get; set; }

        public string Message { get; set; }

        public Exception Exception { get; set; }
    }
}