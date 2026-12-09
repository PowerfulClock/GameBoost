using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GameBoost
{
    // "RGB hardware report": everything needed to add support for an unknown lighting controller, in one text file.
    // Lists every USB/HID device (IDs, usage pages, report sizes, product names), Lenovo / lighting WMI interfaces,
    // the system and board model, GPUs and the last scan log. No personal files or settings are included.
    static class RgbReport
    {
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder b, int len);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetManufacturerString(SafeFileHandle h, StringBuilder b, int len);
        public static string Build()
        {
            var sb = new StringBuilder();
            sb.AppendLine("GameBoost " + Updater.Current + " RGB hardware report · " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            try { foreach (ManagementObject o in new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem").Get()) sb.AppendLine("PC: " + o["Manufacturer"] + " " + o["Model"]); } catch { }
            try { foreach (ManagementObject o in new ManagementObjectSearcher("SELECT Manufacturer, Product, Version FROM Win32_BaseBoard").Get()) sb.AppendLine("Board: " + o["Manufacturer"] + " " + o["Product"] + " " + o["Version"]); } catch { }
            try { foreach (ManagementObject o in new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController").Get()) sb.AppendLine("GPU: " + o["Name"] + " · " + o["PNPDeviceID"]); } catch { }
            try { foreach (ManagementObject o in new ManagementObjectSearcher("SELECT PartNumber, Manufacturer, Speed FROM Win32_PhysicalMemory").Get()) sb.AppendLine("RAM: " + o["Manufacturer"] + " " + (o["PartNumber"] ?? "").ToString().Trim() + " " + o["Speed"]); } catch { }
            sb.AppendLine(); sb.AppendLine("== HID devices ==");
            foreach (var h in Hid.Enumerate((v, p) => true).OrderBy(x => x.Vid).ThenBy(x => x.Pid))
            {
                string prod = "", man = "";
                try { var b = new StringBuilder(128); if (HidD_GetProductString(h.Handle, b, 256)) prod = b.ToString(); b.Clear(); if (HidD_GetManufacturerString(h.Handle, b, 256)) man = b.ToString(); } catch { }
                sb.AppendLine(h.Vid.ToString("X4") + ":" + h.Pid.ToString("X4") + (h.Interface >= 0 ? " mi" + h.Interface : "") + "  page " + h.UsagePage.ToString("X4") + " usage " + h.Usage.ToString("X2") + "  feature " + h.FeatureLen + " out " + h.OutputLen + "  " + man + " " + prod);
                h.Dispose();
            }
            sb.AppendLine(); sb.AppendLine("== USB devices (incl. ones Windows won't open) ==");
            try { foreach (ManagementObject o in new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\\\VID%' OR PNPDeviceID LIKE 'HID\\\\VID%'").Get()) sb.AppendLine((o["PNPDeviceID"] ?? "").ToString().Split('\\').Take(2).Aggregate((a, b) => a + "\\" + b) + "  " + o["Name"]); } catch (Exception ex) { sb.AppendLine("  (" + ex.Message + ")"); }
            sb.AppendLine(); sb.AppendLine("== Lighting / Lenovo WMI interfaces ==");
            try
            {
                foreach (ManagementClass c in new ManagementClass("root\\WMI", "", null).GetSubclasses(new EnumerationOptions { EnumerateDeep = true }))
                {
                    string n = c.ClassPath.ClassName;
                    if (!System.Text.RegularExpressions.Regex.IsMatch(n, "LENOVO|LIGHT|LED|RGB|GAMEZONE|AURA|MSI|GIGABYTE|ACER|DELL|ALIENWARE|HP_|OMEN", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
                    sb.AppendLine(n + ": " + string.Join(", ", c.Methods.Cast<MethodData>().Select(m => m.Name)));
                }
            }
            catch (Exception ex) { sb.AppendLine("  (" + ex.Message + ")"); }
            sb.AppendLine(); sb.AppendLine("== Last RGB scan ==");
            sb.AppendLine(RgbIo.LastLog);
            return sb.ToString();
        }
        public static string Save()
        {
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "GameBoost RGB report.txt");
            File.WriteAllText(p, Build()); return p;
        }
    }
}
