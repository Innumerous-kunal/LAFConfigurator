using LAFConfigurator.Services.Infrastructure;

namespace LAFConfigurator.Services
{
    /// <summary>
    /// Chooses the PDM implementation at COMPILE time. When the project is built with
    /// the PDM interop present, the PDM symbol is defined and the real PdmService is
    /// used. Otherwise the offline NullPdmService is used and no EPDM type is touched.
    /// </summary>
    public static class PdmServiceFactory
    {
        public static IPdmService Create()
        {
#if PDM
            LoggerService.Log("PdmServiceFactory", "PDM build: using real PdmService.");
            return new global::PdmService();
#else
            LoggerService.Log("PdmServiceFactory", "No-PDM build: using offline NullPdmService.");
            return new NullPdmService();
#endif
        }
    }
}
