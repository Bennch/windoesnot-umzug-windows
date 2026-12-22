using System.Text.Json;
using Igloo.Core.Abstractions;
using Igloo.UsbWriter;
using Microsoft.Extensions.Logging.Abstractions;

// Console harness for the Windows VM tests: same service as the app, no UI.
//   list
//   write <diskIndex> <iso> <sha256>                 (must be offered by the inventory)
//   write-forced <diskIndex> <iso> <sha256> [wrong]   (bypasses the list; must be REJECTED, or with a real index must write)
var svc = new UsbWriterService(NullLogger<UsbWriterService>.Instance);
var json = new JsonSerializerOptions { WriteIndented = true };
try
{
    switch (args.Length > 0 ? args[0] : "")
    {
        case "list":
        {
            var offered = await svc.EnumerateDrivesAsync();
            using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                Console.WriteLine($"WHO name={id.Name} system={id.IsSystem} admin={new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)} groups={string.Join(";", id.Groups?.Select(g => g.Value) ?? [])}");
            Console.WriteLine("DIAG " + UsbInventory.Diagnose().Replace("\r\n", " | ").Replace("\n", " | "));
            Console.WriteLine("OFFERED " + JsonSerializer.Serialize(offered, json));
            foreach (var e in UsbInventory.Read(null, AppContext.BaseDirectory))
                Console.WriteLine($"INVENTORY index={e.Index} model={e.Model} size={e.SizeBytes} letters='{e.Letters}' media='{e.MediaType}' complete={e.Facts.InventoryComplete} usb={e.Facts.IsUsb} removable={e.Facts.IsRemovable} protected={e.Facts.HasProtectedVolume} app={e.Facts.ContainsSourceOrApp}");
            return 0;
        }
        case "write" or "write-forced":
        {
            int index = int.Parse(args[1]);
            string iso = args[2], sha = args[3];
            bool wrong = args.Length > 4 && args[4] == "wrong";
            UsbDriveInfo? drive;
            if (args[0] == "write")
            {
                drive = (await svc.EnumerateDrivesAsync()).FirstOrDefault(d => d.DriveIndex == index);
                if (drive is null) { Console.WriteLine("REJECTED_NOT_OFFERED"); return 2; }
            }
            else
            {
                var real = UsbInventory.Read(iso, AppContext.BaseDirectory).FirstOrDefault(e => e.Index == index);
                drive = new UsbDriveInfo(index, "forced", real?.SizeBytes ?? 8L << 30, $@"\\.\PHYSICALDRIVE{index}",
                    wrong ? "bogus|serial|1" : real?.Identity, "");
            }
            var progress = new Progress<UsbWriteProgress>(p =>
            {
                if (p.BytesTotal > 0 && (p.BytesWritten * 100 / p.BytesTotal) % 10 == 0)
                    Console.WriteLine($"PROGRESS {p.Phase} {p.BytesWritten * 100 / p.BytesTotal}%");
            });
            await svc.WriteAsync(drive, iso, sha, progress);
            Console.WriteLine("WRITE_OK");
            return 0;
        }
        default:
            Console.WriteLine("usage: list | write | write-forced");
            return 64;
    }
}
catch (Exception ex)
{
    Console.WriteLine("EXCEPTION " + ex.GetType().Name + ": " + ex.Message);
    return args.Length > 0 && args[0] == "write-forced" ? 3 : 1;
}
