using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

public static class CableListen {
    [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator {}
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Devices { void Enum(); void Default(); void GetDevice([MarshalAs(UnmanagedType.LPWStr)]string id,out Device device); }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Device { void Activate(); void OpenPropertyStore(uint mode,out Store store); }
    [StructLayout(LayoutKind.Sequential)] struct Key { public Guid fmt; public uint pid; }
    [StructLayout(LayoutKind.Explicit,Size=24)] struct Variant {
        [FieldOffset(0)] public ushort type;
        [FieldOffset(8)] public short flag;
    }
    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Store { void Count(); void At(); void GetValue(ref Key k,out Variant v); void SetValue(ref Key k,ref Variant v); void Commit(); }
    static string Endpoint(){
        using(var root=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture")){
            foreach(string id in root.GetSubKeyNames()){
                using(var device=root.OpenSubKey(id))
                using(var props=device.OpenSubKey("Properties")){
                    if(props!=null && Convert.ToInt32(device.GetValue("DeviceState"))==1 &&
                       String.Equals(props.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") as string,"CABLE Output",StringComparison.OrdinalIgnoreCase) &&
                       Convert.ToString(props.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6")).IndexOf("VB-Audio",StringComparison.OrdinalIgnoreCase)>=0)
                        return "{0.0.1.00000000}."+id;
                }
            }
        }
        throw new InvalidOperationException("找不到活动的 CABLE Output");
    }
    public static bool Access(bool? desired){
        Devices list=(Devices)new Enumerator();Device device=null;Store store=null;
        try {
            list.GetDevice(Endpoint(),out device);
            device.OpenPropertyStore(desired.HasValue ? 2u : 0u,out store);
            var key=new Key{fmt=new Guid("24DBB0FC-9311-4B3D-9CF0-18FF155639D4"),pid=1};
            if(desired.HasValue){
                var value=new Variant{type=11,flag=(short)(desired.Value ? -1 : 0)};
                store.SetValue(ref key,ref value);store.Commit();
            }
            Variant actual;store.GetValue(ref key,out actual);
            return actual.type==11 && actual.flag!=0;
        } finally {
            if(store!=null)Marshal.ReleaseComObject(store);
            if(device!=null)Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(list);
        }
    }
}
