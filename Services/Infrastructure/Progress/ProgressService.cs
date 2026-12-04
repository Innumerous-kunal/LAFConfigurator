using System;

namespace LAFConfigurator.Services.Infrastructure
{
    public static class ProgressService
    {
        public static event Action<int, string> ProgressChanged;

        public static void Report(
            int percent,
            string message)
        {
            ProgressChanged?.Invoke(
                percent,
                message);
        }
    }
}