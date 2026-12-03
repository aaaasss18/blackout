// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

[assembly: AssemblyTitle("Blackout")]
[assembly: AssemblyDescription("PC lighting, display and cooling workbench")]
[assembly: AssemblyProduct("Blackout")]
[assembly: AssemblyVersion("3.7.0.0")]
[assembly: AssemblyFileVersion("3.7.0.0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]

internal static class App
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args.Length==2 && (args[0]=="--enable-cooling" || args[0]=="--remove-cooling"))
        {
            try {return args[0]=="--enable-cooling"?CoolingAccess.Install(args[1]):CoolingAccess.Remove(args[1]);}
            catch(System.ComponentModel.Win32Exception){return 9;}
            catch(IOException){return 9;}
            catch(UnauthorizedAccessException){return 4;}
            catch(ArgumentException){return 64;}
        }
        if(args.Length==0)LocalState.SeedPortable();
        Ui.Start(args.Length>0 && (args[0]=="--check-layout" || args[0]=="--self-test"));
        bool simulator = args.Length == 1 && args[0] == "--simulator";
        if (args.Length == 0 || simulator)
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            try { return application.Run(new BenchWindow(false, simulator)); }
            catch (Exception error)
            {
                LogIfPossible(error.ToString());
                MessageBox.Show(Ui.T("Blackout не удалось открыть.\n\n") + error.Message, "Blackout",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        try
        {
            if(args.Length==1 && args[0]=="--cooling-worker")return CoolingWorker.Run();
            if(args.Length==1 && args[0]=="--native-adapter")return NativeBench.Worker();
            if(args[0]=="--ram-light-session" || args[0]=="--ram-channel-check") return RamLightPipe.Serve(args,args[0]=="--ram-channel-check");
            if (args.Length == 1 && args[0] == LocalState.StartupArgument) return RunAtLogon();
            return RunCli(args);
        }
        catch (Exception error)
        {
            bool diagnostic = args[0] == "--self-test" || args[0] == "--check-layout";
            Console.Error.WriteLine(diagnostic ? error.ToString() : error.Message);
            LogIfPossible(Ui.T("Ошибка Blackout") + Environment.NewLine + error.Message);
            return 1;
        }
    }

    private static int RunAtLogon()
    {
        LightingReport report = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            report = Lighting.Off(DevicePart.Screen, false);
            if (report.Results[0].Kind != ResultKind.Unavailable || attempt == 3) break;
            Thread.Sleep(1500);
        }
        LogIfPossible(Ui.T("Вход в Windows") + Environment.NewLine + report.LogText());
        return report.Results[0].Succeeded ? 0 : 1;
    }

    private static int RunCli(string[] args)
    {
#if BLACKOUT_CONSOLE
        return RunCliCommand(args);
#else
        TextWriter output = Console.Out, error = Console.Error;
        using (var log = new StringWriter())
        {
            Console.SetOut(log);
            Console.SetError(log);
            try { return RunCliCommand(args); }
            finally
            {
                Console.SetOut(output);
                Console.SetError(error);
                LogIfPossible(Ui.T("Командная строка") + Environment.NewLine + log.ToString());
            }
        }
#endif
    }

    private static int RunCliCommand(string[] args)
    {
        if(args[0]=="--scan" || args[0]=="--off-all"){
            bool scan=args[0]=="--scan",save=!scan&&args.Length==2&&args[1]=="--persist";
            if(args.Length!=1&&!save)return 64;
            return Task.Run(async ()=>{
                using(var hub=new AdapterHub()){hub.Add(new ProcessBench("native",LocalState.Executable,true));hub.Add(new WindowsBench());
                    var data=await hub.Scan();foreach(var d in data)Console.WriteLine(d.Name+" · "+BenchNames.State(d.Health)+" · "+d.Zones.Count+Ui.T(" зон"));
                    foreach(var report in hub.Diagnostics)Console.WriteLine(report.Key+" · "+report.Value);
                    if(scan)return data.Any(d=>d.Ready)?0:1;
                    if(data.Any(d=>d.Ready&&d.RequiresMemoryAccess))
                    {Console.Error.WriteLine(Ui.T("Драйвер памяти требует разрешения на запись. Открой Blackout или терминал с правами администратора."));return 1;}
                    var s=new BenchSession();s.Inventory(data);s.Open(s.Preset(3));var notes=await s.SendReport(hub,"stop",s.Profile.Lights,save);
                    foreach(var note in notes)Console.WriteLine(note.Describe());return data.All(d=>d.Ready) && notes.All(n=>n.Ok)?0:1;}
            }).GetAwaiter().GetResult();
        }
        if (args.Length == 1 && args[0] == "--self-test") {int legacy=Blackout.RunCommand(args);if(legacy!=0)return legacy;return BenchChecks.Run(null);}
        if(args.Length==2 && args[0]=="--check-layout")return BenchChecks.Run(Path.GetFullPath(args[1]));
        return Lighting.Exclusive(() => Blackout.RunCommand(args));
    }

    internal static void LogIfPossible(string text)
    {
        try { LocalState.Log(text); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
