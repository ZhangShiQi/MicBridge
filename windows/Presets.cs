using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

sealed class ChainPreset {
    public readonly Effect[] Layers;
    public readonly bool Enabled;
    public ChainPreset(Effect[] layers,bool enabled){Layers=layers;Enabled=enabled;}
    public static readonly string Factory="默认人声";
    public static string DirectoryPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MicBridge","Presets");
    static string FilePath(string name){
        if(String.IsNullOrWhiteSpace(name) || name.Length>48 || name!=name.Trim() || name==Factory)
            throw new ArgumentException("请输入 1 至 48 个字符的预设名，并避开内置预设名称。");
        return Path.Combine(DirectoryPath,BitConverter.ToString(Encoding.UTF8.GetBytes(name)).Replace("-","")+".xml");
    }
    public static string[] Names(){
        if(!Directory.Exists(DirectoryPath))return new string[0];
        return Directory.GetFiles(DirectoryPath,"*.xml").Select(Path.GetFileNameWithoutExtension)
            .Where(n=>n.Length>0 && n.Length%2==0 && n.All(Uri.IsHexDigit))
            .Select(n=>Encoding.UTF8.GetString(Enumerable.Range(0,n.Length/2).Select(i=>Convert.ToByte(n.Substring(2*i,2),16)).ToArray()))
            .OrderBy(n=>n,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    public void Save(string name,bool overwrite){
        string path=FilePath(name);
        Directory.CreateDirectory(DirectoryPath);
        string tmp=Path.Combine(DirectoryPath,Guid.NewGuid()+".tmp");
        try {
            var xml=new XElement("chain",new XAttribute("version",1),new XAttribute("enabled",Enabled),
                Layers.Select(e=>new XElement("layer",new XAttribute("kind",e.Kind),new XAttribute("enabled",e.Enabled),
                    e.Values.Select(v=>new XElement("parameter",v)))));
            xml.Save(tmp);
            if(overwrite) File.Replace(tmp,path,null);
            else File.Move(tmp,path);
        } finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static ChainPreset Load(string name){
        if(name==Factory)return new ChainPreset(Effect.Preset(),true);
        var xml=XElement.Load(FilePath(name));
        if(xml.Name!="chain" || (int)xml.Attribute("version")!=1)throw new InvalidDataException("预设格式不兼容。");
        var layers=xml.Elements("layer").Select(node=>{
            EffectKind kind=(EffectKind)Enum.Parse(typeof(EffectKind),(string)node.Attribute("kind"));
            var specs=Effect.Parameters[(int)kind];
            var values=node.Elements("parameter").Select(v=>(int)v).ToArray();
            if(values.Length!=specs.Length || values.Where((v,i)=>v<specs[i].Min || v>specs[i].Max).Any())
                throw new InvalidDataException("效果参数超出范围。");
            return new Effect(kind){Enabled=(bool)node.Attribute("enabled"),Values=values};
        }).ToArray();
        return new ChainPreset(layers,(bool)xml.Attribute("enabled"));
    }
}
