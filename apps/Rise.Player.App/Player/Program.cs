using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Rise.App.Player;
using System;
using System.Threading;

namespace Rise.App;

public static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Rise.Library.Native.RiseCoreFiles.Load();
        if (LaunchPlan.IsForMenu(args))
        {
            FileMenu.Serve();
            return;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
        Rise.Library.Native.RiseConverter.Finish(TimeSpan.FromSeconds(5));
    }
}
