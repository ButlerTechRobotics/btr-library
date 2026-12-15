using System;
using System.Collections.Generic;
using BtrLibrary;

internal static class Program
{
    private static void Main(string[] args)
    {
        int port = args.Length > 0 ? int.Parse(args[0]) : 47116;
        string token = args.Length > 1 ? args[1] : "test-token";
        var items = LibraryIndex.Scan(Settings.LibraryRoot);
        Console.WriteLine($"{items.Count} library parts from {Settings.LibraryRoot}");

        // No SOLIDWORKS: UI-thread calls run inline and app is null, so SOLIDWORKS tools fail cleanly.
        var tools = new BridgeTools(null, () => items, f => f(), s => Console.WriteLine("status: " + s));
        using (var bridge = new Bridge(port, token, tools))
        {
            bridge.Start();
            Console.WriteLine("Listening on " + bridge.Url + "  (Enter to stop)");
            if (Console.IsInputRedirected) System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
            else Console.ReadLine();
        }
    }
}
