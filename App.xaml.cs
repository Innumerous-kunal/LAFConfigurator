using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace LAFConfigurator
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        // Install the EPDM interop resolver before anything touches PDM, so EPDM.Interop.epdm is
        // loaded from the SOLIDWORKS PDM installation on this machine (it is NOT copied beside the
        // exe). Runs at 'new App()' in the generated Main, before any window or service.
        static App()
        {
#if PDM
            LAFConfigurator.Services.Infrastructure.PdmAssemblyResolver.Install();
#endif
        }
    }
}
