using System;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Linq;

sealed class PhoneInput : IDisposable {
    internal const int Port=48620;
    readonly TcpListener listener;
    TcpClient client;
    readonly Stopwatch idle=Stopwatch.StartNew();
    readonly byte[] frame=new byte[Buffer.Samples*2];
    readonly byte[] header=new byte[4];
    int filled;
    bool handshake;
    internal volatile string Status="等待 iPhone";
    public PhoneInput(){
        listener=new TcpListener(IPAddress.Any,Port);
        listener.Start(1);
    }
    internal static string Addresses(){
        try{return String.Join(" / ",Dns.GetHostAddresses(Dns.GetHostName())
            .Where(a=>a.AddressFamily==AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)).Select(a=>a.ToString()));}
        catch(SocketException){return "";}
    }
    void Disconnect(){
        if(client!=null)client.Close();
        client=null;filled=0;handshake=false;Status="等待 iPhone";
    }
    public int Read(short[] samples){
        if(client==null){
            if(!listener.Pending())return 0;
            client=listener.AcceptTcpClient();idle.Restart();
        }
        try{
            Socket s=client.Client;
            if(!s.Poll(0,SelectMode.SelectRead)){
                if(idle.ElapsedMilliseconds>4000)Disconnect();
                return 0;
            }
            byte[] target=handshake ? frame : header;
            int n=s.Receive(target,filled,target.Length-filled,SocketFlags.None);
            if(n==0){Disconnect();return 0;}
            filled+=n;idle.Restart();
            if(filled<target.Length)return 0;
            filled=0;
            if(!handshake){
                if(System.Text.Encoding.ASCII.GetString(header)!="MBR1"){Disconnect();return 0;}
                handshake=true;Status="iPhone 已连接";return 0;
            }
            System.Buffer.BlockCopy(frame,0,samples,0,frame.Length);return Buffer.Samples;
        }catch(SocketException){Disconnect();return 0;}
    }
    public void Dispose(){Disconnect();listener.Stop();}
}
