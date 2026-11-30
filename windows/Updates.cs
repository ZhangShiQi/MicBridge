using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Windows.Forms;

internal static class Updates {
    const string Repo="https://github.com/ZhangShiQi/MicBridge";
    const string Api="https://api.github.com/repos/ZhangShiQi/MicBridge/releases/latest";
    internal static readonly Version Current=typeof(Updates).Assembly.GetName().Version;
    internal static string Launcher {
        get {
            var dir=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            if(dir.Parent!=null && dir.Parent.Name==".micbridge-updates" && dir.Parent.Parent!=null)
                return Path.Combine(dir.Parent.Parent.FullName,"MicBridge.exe");
            return Application.ExecutablePath;
        }
    }
    static string Cache {get{return Path.Combine(Path.GetDirectoryName(Launcher),".micbridge-updates");}}
    [DataContract] internal class Asset {
        [DataMember] public string name {get;set;}
        [DataMember] public string digest {get;set;}
        [DataMember] public string browser_download_url {get;set;}
        [DataMember] public long size {get;set;}
    }
    [DataContract] internal class Release {
        [DataMember] public string tag_name {get;set;}
        [DataMember] public bool draft {get;set;}
        [DataMember] public bool prerelease {get;set;}
        [DataMember] public Asset[] assets {get;set;}
    }
    static HttpWebRequest Request(string url){
        if(ServicePointManager.SecurityProtocol!=SecurityProtocolType.SystemDefault)
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        var request=(HttpWebRequest)WebRequest.Create(url);
        request.UserAgent="MicBridge/"+Current.ToString(3);
        request.Timeout=20000;request.ReadWriteTimeout=30000;
        return request;
    }
    static Version FileVersion(string path){
        return new Version(FileVersionInfo.GetVersionInfo(path).FileVersion);
    }
    internal static string LatestInstalled(){
        if(!Directory.Exists(Cache))return null;
        string best=null;Version highest=Current;
        foreach(string dir in Directory.GetDirectories(Cache)){
            Version version;
            if(!Version.TryParse(Path.GetFileName(dir),out version) || version<=highest)continue;
            string exe=Path.Combine(dir,"MicBridge.exe");
            if(!File.Exists(exe))continue;
            try {if(FileVersion(exe)!=version)continue;}
            catch(FormatException){continue;}
            highest=version;best=exe;
        }
        return best;
    }
    internal static bool StartInstalled(bool login){
        string exe=LatestInstalled();if(exe==null)return false;
        using(Process.Start(new ProcessStartInfo(exe,login ? "--autostart" : ""){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)})){}
        return true;
    }
    internal static string Check(){
        Release release;
        using(var reply=Request(Api).GetResponse())
        using(var stream=reply.GetResponseStream())
            release=(Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
        Version version;
        if(release.draft || release.prerelease || release.tag_name==null || !release.tag_name.StartsWith("v") ||
           !Version.TryParse(release.tag_name.Substring(1),out version) || version.Build<0 || version.Revision>=0)
            throw new InvalidDataException("发布版本号无效。");
        version=new Version(version.Major,version.Minor,version.Build,0);
        if(version<=Current)return null;
        string name="MicBridge-"+version.ToString(3)+"-Windows.zip";
        string url=Repo+"/releases/download/"+release.tag_name+"/"+name;
        var asset=(release.assets ?? new Asset[0]).SingleOrDefault(a=>a.name==name && a.browser_download_url==url);
        if(asset==null || asset.size<=0 || asset.size>64*1024*1024 || asset.digest==null ||
            !System.Text.RegularExpressions.Regex.IsMatch(asset.digest,@"^sha256:[0-9a-fA-F]{64}$"))
            throw new InvalidDataException("发布包或其 SHA-256 校验值缺失。");
        string target=Path.Combine(Cache,version.ToString());
        if(File.Exists(Path.Combine(target,"MicBridge.exe")) && FileVersion(Path.Combine(target,"MicBridge.exe"))==version)return version.ToString(3);
        Directory.CreateDirectory(Cache);
        string stage=Path.Combine(Cache,"pending-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try{
            string zip=Path.Combine(stage,"download.zip");
            using(var response=Request(url).GetResponse())
            using(var src=response.GetResponseStream())
            using(var dst=File.Create(zip)){
                byte[] block=new byte[81920];int n;
                while((n=src.Read(block,0,block.Length))>0){
                    if(dst.Length+n>asset.size)throw new InvalidDataException("下载包超出声明大小。");
                    dst.Write(block,0,n);
                }
                if(dst.Length!=asset.size)throw new EndOfStreamException("发布包下载不完整。");
            }
            VerifyAndExtract(zip,stage,asset.digest.Substring(7),version);
            File.Delete(zip);
            try{Directory.Move(stage,target);}
            catch(IOException){if(!File.Exists(Path.Combine(target,"MicBridge.exe")) || FileVersion(Path.Combine(target,"MicBridge.exe"))!=version)throw;}
            return version.ToString(3);
        }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
    }
    internal static void VerifyAndExtract(string zip,string stage,string expected,Version version){
        using(var file=File.OpenRead(zip))
        using(var sha=SHA256.Create()){
            if(!String.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-",""),expected,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("发布包校验失败。");
            file.Position=0;
            using(var archive=new ZipArchive(file,ZipArchiveMode.Read)){
                foreach(var name in new[]{"MicBridge.exe","vendor/VBCABLE.zip","README.md"}){
                    var entry=archive.Entries.Single(e=>e.FullName.Replace('\\','/')==name);
                    if(entry.Length>64*1024*1024)throw new InvalidDataException("文件过大。");
                    string path=Path.Combine(stage,name);Directory.CreateDirectory(Path.GetDirectoryName(path));
                    entry.ExtractToFile(path);
                }
            }
        }
        string exe=Path.Combine(stage,"MicBridge.exe");
        if(FileVersion(exe)!=version)throw new InvalidDataException("程序版本与标签不符。");
        using(var test=Process.Start(new ProcessStartInfo(exe,"--check"){UseShellExecute=false,CreateNoWindow=true})){
            if(!test.WaitForExit(15000)){test.Kill();test.WaitForExit();throw new TimeoutException("新版自检超时。");}
            if(test.ExitCode!=0)throw new InvalidDataException("新版音频自检失败。");
        }
    }
}
