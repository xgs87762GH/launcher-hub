// vmrun.exe stub used by tests\smoke.ps1. No VMware involved: the VM state is a text
// file and the behaviour is chosen by LH_VM_MODE, so the real s01-vm-power.ps1 can be
// exercised (fast stop, Tools error, hang, timeout, hard stop) without touching a VM.
//
//   list                     -> "Total running VMs: 1" + LH_VM_VMX when state=running
//   start <vmx> [gui]        -> state=running
//   stop <vmx> soft          -> LH_VM_MODE: normal|tools|hang|listfail
//   stop <vmx> hard          -> state=stopped
//   checkToolsState          -> installed
using System;
using System.IO;
using System.Threading;

internal static class Program
{
    private static string StateFile
    {
        get { return Environment.GetEnvironmentVariable("LH_VM_STATE_FILE") ?? string.Empty; }
    }

    private static string Mode
    {
        get { return (Environment.GetEnvironmentVariable("LH_VM_MODE") ?? "normal").ToLowerInvariant(); }
    }

    private static string VmxPath
    {
        get { return Environment.GetEnvironmentVariable("LH_VM_VMX") ?? string.Empty; }
    }

    private static string ReadState()
    {
        try { return File.Exists(StateFile) ? File.ReadAllText(StateFile).Trim() : "stopped"; }
        catch { return "stopped"; }
    }

    private static void WriteState(string state)
    {
        try { File.WriteAllText(StateFile, state); } catch { }
    }

    private static int Main(string[] args)
    {
        string verb = string.Empty;
        foreach (string raw in args)
        {
            string a = raw.ToLowerInvariant();
            if (a == "list" || a == "stop" || a == "start" || a == "checktoolsstate") verb = a;
        }

        string mode = args.Length > 0 ? args[args.Length - 1].ToLowerInvariant() : string.Empty;

        if (verb == "list")
        {
            if (Mode == "listfail")
            {
                Console.Error.WriteLine("Error: Could not connect to VMware");
                return 1;
            }

            if (ReadState() == "running")
            {
                Console.WriteLine("Total running VMs: 1");
                Console.WriteLine(VmxPath);
            }
            else
            {
                Console.WriteLine("Total running VMs: 0");
            }
            return 0;
        }

        if (verb == "checktoolsstate")
        {
            Console.WriteLine("installed");
            return 0;
        }

        if (verb == "start")
        {
            WriteState("running");
            Console.WriteLine("started");
            return 0;
        }

        if (verb == "stop")
        {
            if (mode == "hard")
            {
                WriteState("stopped");
                Console.WriteLine("hard stopped");
                return 0;
            }

            if (Mode == "tools")
            {
                Console.Error.WriteLine("Error: VMware Tools is not running in the guest.");
                return 1;
            }

            if (Mode == "hang")
            {
                Thread.Sleep(60000);
                return 0;
            }

            int delay = 1500;
            int parsed;
            if (int.TryParse(Environment.GetEnvironmentVariable("LH_VM_DELAY_MS"), out parsed)) delay = parsed;
            Thread.Sleep(delay);
            WriteState("stopped");
            Console.WriteLine("stopped");
            return 0;
        }

        Console.Error.WriteLine("stub: unknown verb");
        return 2;
    }
}
