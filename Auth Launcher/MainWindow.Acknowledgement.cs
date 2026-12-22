namespace SptAuth;

public partial class MainWindow
{
    private TaskCompletionSource<bool>? _acknowledgement;
    private bool _keepAcknowledgement;
    private bool _acknowledgementClosing;
    private Action? _acknowledgementAlternate;

    private void SetupAcknowledgement()
    {
        AcknowledgeOk.Click+=async (_,_)=>await FinishAcknowledgement(true);
        AcknowledgeCancel.Click+=async (_,_)=>await FinishAcknowledgement(false);
        AcknowledgeAlternate.Click+=async (_,_)=>{
            if(_acknowledgementClosing)return;
            _acknowledgementAlternate?.Invoke();
            await FinishAcknowledgement(false);
        };
    }

    private Task<bool> ShowAcknowledgement(string title,string body,bool ask=false,bool keepForDismiss=false,string? acceptText=null,string? alternateText=null,Action? alternate=null)
    {
        if(_acknowledgement!=null)return Task.FromResult(false);
        var reply=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _acknowledgement=reply;
        _keepAcknowledgement=keepForDismiss;
        AcknowledgeTitle.Text=title;
        AcknowledgeBody.Text=body;
        AcknowledgeCancel.IsVisible=ask;
        AcknowledgeOk.Content=acceptText??"OK";
        AcknowledgeAlternate.Content=alternateText;
        AcknowledgeAlternate.IsVisible=alternate!=null;
        _acknowledgementAlternate=alternate;
        AcknowledgeOverlay.Opacity=1;
        AcknowledgeOverlay.IsHitTestVisible=true;
        AcknowledgeOverlay.IsVisible=true;
        Reveal(AcknowledgeOverlay,0);
        if(ask)AcknowledgeCancel.Focus();
        else AcknowledgeOk.Focus();
        return reply.Task;
    }

    private async Task FinishAcknowledgement(bool accepted)
    {
        if(_acknowledgement is not {} reply || _acknowledgementClosing)return;
        _acknowledgementClosing=true;
        AcknowledgeOverlay.IsHitTestVisible=false;
        if(!_keepAcknowledgement)
        {
            await Fade(AcknowledgeOverlay,0,()=>_acknowledgement==reply,150);
            AcknowledgeOverlay.IsVisible=false;
        }
        if(_acknowledgement!=reply)return;
        _acknowledgement=null;
        _acknowledgementAlternate=null;
        _acknowledgementClosing=false;
        reply.TrySetResult(accepted);
    }

    private void ResetAcknowledgement()
    {
        _acknowledgement?.TrySetResult(false);
        _acknowledgement=null;
        _acknowledgementAlternate=null;
        _acknowledgementClosing=false;
        AcknowledgeOverlay.IsVisible=false;
    }
}
