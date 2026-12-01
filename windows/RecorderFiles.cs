using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;

sealed partial class RecorderForm {
    readonly ContextMenuStrip fileMenu=new ContextMenuStrip();
    bool copying,refreshing;
    public bool SavingCopy {get{return copying;}}
    void SetupFileMenu(Control top){
        var more=new Button{Text="•••",Dock=DockStyle.Right,Width=44,FlatStyle=FlatStyle.Flat,
            ForeColor=ForeColor,BackColor=surface,AccessibleName="录音文件操作"};
        more.FlatAppearance.BorderSize=0;tips.SetToolTip(more,"录音文件操作");
        top.Controls.Add(more);more.BringToFront();
        // Dock edge buttons before the fill title.
        title.BringToFront();
        var rename=fileMenu.Items.Add("重命名…",null,delegate{RenameFile();});
        var save=fileMenu.Items.Add("另存为 WAV…",null,delegate{ExportFile();});
        var locate=fileMenu.Items.Add("在文件夹中显示",null,delegate{LocateFile();});
        fileMenu.Items.Add(new ToolStripSeparator());
        var remove=fileMenu.Items.Add("移到回收站…",null,delegate{RecycleFile();});
        fileMenu.Opening+=delegate{
            bool hasFile=session==null && selected!=null && !copying;
            rename.Enabled=save.Enabled=remove.Enabled=hasFile;
            locate.Text=hasFile ? "在文件夹中显示" : "打开录音文件夹";
        };
        more.Click+=delegate{fileMenu.Show(more,new Point(0,more.Height));};
        files.ContextMenuStrip=fileMenu;
        files.MouseDown+=delegate(object sender,MouseEventArgs e){
            if(e.Button==MouseButtons.Right)files.SelectedIndex=files.IndexFromPoint(e.Location);
        };
        files.KeyDown+=delegate(object sender,KeyEventArgs e){
            if(session!=null || copying || selected==null)return;
            if(e.KeyCode==Keys.F2){e.SuppressKeyPress=true;RenameFile();}
            if(e.KeyCode==Keys.Delete){e.SuppressKeyPress=true;RecycleFile();}
        };
    }
    string SelectedPath(){
        string path=Path.Combine(folder,selected);
        if(!File.Exists(path))throw new FileNotFoundException("文件已移走或删除，请重新选择录音。",path);
        return path;
    }
    void FileError(Exception e){
        if(selected!=null && !File.Exists(Path.Combine(folder,selected)))RefreshFiles();
        notice=e.Message;
        MessageBox.Show(this,e.Message,"录音文件",MessageBoxButtons.OK,MessageBoxIcon.Information);
    }
    void LocateFile(){
        try{
            Directory.CreateDirectory(folder);
            string args=session==null && selected!=null ? "/select,\""+SelectedPath()+"\"" : "\""+folder+"\"";
            Process.Start(new ProcessStartInfo("explorer.exe",args){UseShellExecute=true});
        }catch(Exception e){FileError(e);}
    }
    static string Suffix(string file){
        return file.EndsWith(".partial.wav",StringComparison.OrdinalIgnoreCase) ? ".partial.wav" : ".wav";
    }
    void RenameSelectedTo(string stem){
        string old=SelectedPath(),suffix=Suffix(selected);
        stem=stem.Trim();
        if(stem.Length==0 || stem.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || stem.EndsWith("."))
            throw new ArgumentException("请输入有效的文件名。");
        string name=stem+suffix;
        if(name==selected)return;
        string target=Path.Combine(folder,name);
        if(!String.Equals(old,target,StringComparison.OrdinalIgnoreCase) && File.Exists(target))
            throw new IOException("已有同名录音，请换一个名称。");
        ClosePlayer();File.Move(old,target);
        RefreshFiles(name);notice="已重命名";
    }
    void RenameFile(){
        string name=selected;
        using(var dialog=new Form{Text="重命名录音",ClientSize=new Size(390,108),Font=Font,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,StartPosition=FormStartPosition.CenterParent}){
            var edit=new TextBox{Text=name.Substring(0,name.Length-Suffix(name).Length),AccessibleName="录音名称"};
            edit.SetBounds(16,16,358,28);edit.SelectAll();
            var ok=new Button{Text="保存",DialogResult=DialogResult.OK};ok.SetBounds(204,62,80,30);
            var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel};cancel.SetBounds(294,62,80,30);
            dialog.Controls.AddRange(new Control[]{edit,ok,cancel});dialog.AcceptButton=ok;dialog.CancelButton=cancel;
            if(dialog.ShowDialog(this)==DialogResult.OK)try{RenameSelectedTo(edit.Text);}catch(Exception e){FileError(e);}
        }
    }
    static void SaveCopy(string original,string target,bool overwrite){
        if(String.Equals(Path.GetFullPath(original),Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择与原录音不同的位置或名称。");
        string temp=Path.Combine(Path.GetDirectoryName(target),".micbridge-"+Guid.NewGuid().ToString("N")+".tmp");
        try{
            File.Copy(original,temp,false);
            if(overwrite && File.Exists(target))File.Replace(temp,target,null);
            else File.Move(temp,target);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    async void ExportFile(){
        try{
            string original=SelectedPath();
            using(var dialog=new SaveFileDialog{Title="另存为 WAV",Filter="WAV 音频 (*.wav)|*.wav",DefaultExt="wav",
                AddExtension=true,OverwritePrompt=true,FileName=selected,InitialDirectory=folder}){
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                string target=dialog.FileName;bool overwrite=File.Exists(target);
                copying=true;notice="正在保存副本";record.Enabled=false;
                await Task.Run(()=>SaveCopy(original,target,overwrite));
                if(String.Equals(Path.GetDirectoryName(target),folder,StringComparison.OrdinalIgnoreCase))RefreshFiles(Path.GetFileName(target));
                notice="副本已保存";
            }
        }catch(Exception e){FileError(e);}finally{copying=false;}
    }
    void RecycleFile(){
        if(MessageBox.Show(this,"将「"+selected+"」移到回收站？","移到回收站",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        try{
            string path=SelectedPath();ClosePlayer();
            FileSystem.DeleteFile(path,UIOption.AllDialogs,RecycleOption.SendToRecycleBin,UICancelOption.ThrowException);
            RefreshFiles();notice="已移到回收站";
        }catch(OperationCanceledException){}catch(Exception e){FileError(e);}
    }
}
