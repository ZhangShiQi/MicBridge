using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

internal static class CableInstaller {
    const string PackageHash = "BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90";
    internal static void Extract(string directory) {
        string package = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vendor", "VBCABLE.zip");
        using (var stream = File.OpenRead(package))
        using (var sha = SHA256.Create()) {
            string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            if (actual != PackageHash) throw new InvalidDataException("VB-CABLE 原包校验失败，请重新解压正式版。");
            stream.Position = 0;
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                archive.ExtractToDirectory(directory);
        }
    }
    internal static int Install() {
        string directory = Path.Combine(Path.GetTempPath(),"MicBridge-Cable-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try {
            Extract(directory);
            string exe = Environment.Is64BitOperatingSystem ? "VBCABLE_Setup_x64.exe" : "VBCABLE_Setup.exe";
            var info = new ProcessStartInfo(Path.Combine(directory,exe),"-i -h"){
                UseShellExecute=true, Verb="runas", WorkingDirectory=directory
            };
            using(var setup=Process.Start(info)){setup.WaitForExit();return setup.ExitCode;}
        } finally {
            try {Directory.Delete(directory,true);} catch(IOException){} catch(UnauthorizedAccessException){}
        }
    }
}
