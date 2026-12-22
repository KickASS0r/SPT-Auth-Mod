using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using System.Text;

namespace SptAuth;
public partial class MainWindow
{
    private string _journal="";
    private int _logRequest;
    private void SetupJournal()
    {
        LogClose.Click+=(_,_)=>Dismiss(ShowMain);
        LogRefresh.Click+=async (_,_)=>await ReadJournal();
        LogCopy.Click+=async (_,_)=>{
            if(_journal.Length>0)JournalInfo.Text=await CopyText(_journal);
        };
    }

    private async Task<string> CopyText(string text)
    {
        try
        {
            if(Clipboard!=null){await Clipboard.SetTextAsync(text);return R("Скопировано","Copied");}
        }
        catch(Exception){ }
        return R("Буфер обмена недоступен","Clipboard unavailable");
    }
    private async void CopyModName(object? sender,RoutedEventArgs e)
    {
        e.Handled=true;
        if(sender is not Button {Tag:string name})return;
        int epoch=++_copyEpoch;
        bool Current()=>epoch==_copyEpoch && ModsPanel.IsVisible;
        var result=await CopyText(name);
        if(!Current())return;
        if(ModCopyStatus.Opacity>0)await Fade(ModCopyStatus,0,Current,110);
        if(!Current())return;
        ModCopyStatus.Text=result+"  ·  "+name;
        await Fade(ModCopyStatus,1,Current,175);
        await Task.Delay(TimeSpan.FromSeconds(10));
        if(!Current())return;
        await Fade(ModCopyStatus,0,Current,230);
        if(Current())ModCopyStatus.Text="";
    }

    private async void ShowJournal()
    {
        if(Locked||ModalBackdrop.IsVisible)return;
        JournalTitle.Text=R("ЖУРНАЛ СЕРВЕРА","SERVER LOG");
        LogCopy.Content=R("Скопировать всё","Copy all");
        ShowModal(JournalPanel);
        await ReadJournal();
    }
    private async Task ReadJournal()
    {
        var id=++_logRequest;
        _journal="";
        LogCopy.IsEnabled=LogRefresh.IsEnabled=false;
        JournalInfo.Text="";
        LogView.Text=R("Чтение…","Reading…");
        try
        {
            var data=await Task.Run(async ()=>{
                using var f=new FileStream(Settings.ServerLogPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var reader=new StreamReader(f,Encoding.UTF8);
                return await reader.ReadToEndAsync();
            });
            if(id!=_logRequest)return;
            _journal=data;
            LogView.Text=data.Length==0?R("Журнал пуст","Log is empty"):data.Length>80000?data[^80000..]:data;
            JournalInfo.Text=data.Length>80000?R("Показан конец журнала · копируется весь текст","Latest entries · Copy includes all lines"):DateTime.Now.ToString("HH:mm:ss");
            LogScroll.ScrollToEnd();
        }
        catch(Exception ex)
        {
            if(id==_logRequest)LogView.Text=ex is FileNotFoundException?R("Журнал появится после запуска сервера через SPT AUTH.","Start the server with SPT AUTH to create a log."):ex.Message;
        }
        finally
        {
            if(id==_logRequest){LogCopy.IsEnabled=_journal.Length>0;LogRefresh.IsEnabled=true;}
        }
    }
}
