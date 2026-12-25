using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Microsoft.Win32;
using NajmCard.Core.Models;
using NajmCard.Core.Services;
using NajmCard.Desktop.Services;

namespace NajmCard.Desktop.Views;

/// <summary>Separate print-only workspace. No generator, delivery gateway, or voucher store writes.</summary>
internal sealed class RadiusPlusPrintWindow : Window
{
    private sealed record DesignChoice(string Label,VoucherCardAppearance Appearance,
        CardPrintOptions Options,string? Profile)
    { public override string ToString()=>Label; }
    private readonly Func<Task<bool>> _authorize;
    private readonly IReadOnlyList<DesignChoice> _designs;
    private readonly TextBlock _summary=PageUi.Hint("اختر ملف طباعة أصليًا من حضرموت راديوس (Excel أو CSV).");
    private readonly TextBlock _status=PageUi.Status();
    private readonly ComboBox _design=new(){MinWidth=280};
    private readonly DocumentViewer _viewer=new();
    private readonly Button _open=PageUi.Button("استيراد Excel / CSV");
    private readonly Button _preview=PageUi.Button("معاينة الدفعة",false);
    private readonly Button _pdf=PageUi.Button("حفظ PDF",false);
    private readonly Button _print=PageUi.Button("طباعة الدفعة",false);
    private RadiusPlusPrintBatch? _batch;
    private (Voucher[] Cards,VoucherCardAppearance Style,CardPrintOptions Options,FixedDocument Document)? _prepared;
    private bool _busy;

    internal RadiusPlusPrintWindow(VoucherStore store,Func<Task<bool>> authorize)
    {
        _authorize=authorize;
        var designs=store.ListRadiusPrintPresets().Select(p=>new DesignChoice(
            $"{p.Profile} — {p.Service} — {p.RouterKey}"+(p.Customer.Length==0?"":$" — {p.Customer}"),
            p.Appearance,p.Print,p.Profile)).ToList();
        designs.Add(new("القالب العام المحفوظ — تأكد من مطابقته للباقة",store.LoadCardAppearance(),new(),null));
        _designs=designs.AsReadOnly();
        Title="تريم كارد — طباعة كروت حضرموت راديوس";
        Width=1050;Height=740;MinWidth=650;MinHeight=500;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FlowDirection=FlowDirection.RightToLeft;
        var root=new DockPanel{LastChildFill=true,Margin=new Thickness(8)};
        var header=PageUi.Column();
        header.Children.Add(PageUi.Title("استيراد كروت حضرموت راديوس للطباعة فقط"));
        header.Children.Add(PageUi.Hint("لا تُنشأ كروت جديدة، ولا تُرسل أو تُضاف إلى MikroTik أو مخزون نجم كارد. راجع حالة الكروت في راديوس قبل الطباعة."));
        header.Children.Add(_summary);
        var controls=new WrapPanel();
        controls.Children.Add(_open);controls.Children.Add(PageUi.Label("قالب الباقة"));controls.Children.Add(_design);
        controls.Children.Add(_preview);controls.Children.Add(_pdf);controls.Children.Add(_print);
        header.Children.Add(controls);header.Children.Add(_status);
        var surface=PageUi.Surface(header);DockPanel.SetDock(surface,Dock.Top);root.Children.Add(surface);root.Children.Add(_viewer);
        Content=root;
        _open.Click+=async(_,_)=>await RunAsync(ImportAsync);
        _preview.Click+=async(_,_)=>await RunAsync(PreviewAsync);
        _pdf.Click+=async(_,_)=>await RunAsync(PdfAsync);
        _print.Click+=async(_,_)=>await RunAsync(PrintAsync);
        _design.SelectionChanged+=(_,_)=>{ClearPreview();UpdateButtons();};
        Closing+=(_,e)=>{if(_busy)e.Cancel=true;};
        Closed+=(_,_)=>{ClearPreview();_batch=null;};
        UpdateButtons();
    }

    private void ClearPreview(){_prepared=null;_viewer.Document=null;}
    private void UpdateButtons()
    {
        _open.IsEnabled=!_busy;_design.IsEnabled=!_busy && _batch is not null;
        _preview.IsEnabled=!_busy && _batch is not null && _design.SelectedItem is DesignChoice;
        _pdf.IsEnabled=_print.IsEnabled=!_busy && _prepared is not null;
    }
    private async Task RunAsync(Func<Task> task)
    {
        if(_busy)return;
        _busy=true;UpdateButtons();
        try
        {
            if(!await _authorize()){ClearPreview();_status.Text="الترخيص غير صالح للطباعة. راجع حالة الترخيص.";return;}
            await task();
        }
        catch(InvalidDataException ex){_status.Text=ex.Message;}
        catch(ArgumentException){_status.Text="إعداد أو ملف غير صالح؛ راجع القالب والبيانات الأصلية.";}
        catch(Exception){_status.Text="تعذرت العملية. لم تُعدّل كروت راديوس؛ راجع الملف أو الطابعة قبل المحاولة مرة أخرى.";}
        finally{_busy=false;UpdateButtons();}
    }
    private async Task ImportAsync()
    {
        var dialog=new OpenFileDialog{Title="استيراد دفعة راديوس للطباعة",Filter="ملفات طباعة راديوس (*.xlsx;*.csv)|*.xlsx;*.csv",CheckFileExists=true};
        if(dialog.ShowDialog(this)!=true)return;
        ClearPreview();_batch=null;_design.ItemsSource=null;_summary.Text="جارٍ فحص الملف…";
        try
        {
            var imported=await Task.Run(()=>RadiusPlusPrintImport.Read(dialog.FileName));
            _batch=imported;
            // Select explicitly, prioritizing the exact package name. No silent fallback.
            _design.ItemsSource=_designs.OrderByDescending(d=>d.Profile==imported.Profile).ToArray();
            _design.SelectedIndex=-1;
            _summary.Text=$"باقة راديوس: {imported.Profile} | الدفعة: {(imported.BatchCode.Length==0?"بدون رقم دفعة":imported.BatchCode)} | {imported.Cards.Count:N0} كرتًا";
            _status.Text="تم التحقق من الملف. اختر القالب ثم عاين جميع الكروت قبل الطباعة.";
        }
        catch
        {
            _summary.Text="لم يتم استيراد أي كرت؛ اختر ملفًا صالحًا من راديوس.";
            throw;
        }
    }
    private Task PreviewAsync()
    {
        if(_batch is not { } batch||_design.SelectedItem is not DesignChoice design)return Task.CompletedTask;
        ClearPreview();
        if(design.Profile!=batch.Profile && MessageBox.Show(this,
            "اسم القالب لا يطابق اسم باقة راديوس. هل راجعت السعر والتصميم وتريد استخدامه للطباعة؟",
            Title,MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return Task.CompletedTask;
        var style=batch.ApplyCredentialVisibility(design.Appearance);
        var options=design.Options with {Duplex="single"};
        var cards=batch.ForRendering();
        var plan=CardPrintLayoutPlanner.Calculate(options,cards.Length);
        if(plan.PdfPages>1000)throw new InvalidDataException("التخطيط يتجاوز 1000 صفحة؛ صدّر أجزاء أصغر.");
        var document=PrintingView.MakeDocument(cards,options,style);
        _prepared=(cards,style,options,document);_viewer.Document=document;
        _status.Text=$"تمت المعاينة: {cards.Length:N0} كرتًا / {plan.PhysicalSheets:N0} ورقة. راجع الأرقام والقالب قبل الإخراج.";
        return Task.CompletedTask;
    }
    private async Task PdfAsync()
    {
        if(_prepared is not { } job)return;
        var dialog=new SaveFileDialog{Title="حفظ ملف الطباعة",Filter="PDF (*.pdf)|*.pdf",DefaultExt=".pdf",AddExtension=true,
            FileName="RadiusPlus-print.pdf",OverwritePrompt=true};
        if(dialog.ShowDialog(this)!=true)return;
        var stage=Path.Combine(Path.GetDirectoryName(dialog.FileName)!,".radiusplus-"+Guid.NewGuid().ToString("N")+".pdf");
        try
        {
            await PrintingView.RenderDocumentPdfOnStaAsync(()=>PrintingView.MakeDocument(job.Cards,job.Options,job.Style),stage);
            if(!await _authorize()){_status.Text="انتهت صلاحية الترخيص قبل حفظ الملف.";ClearPreview();return;}
            if(File.Exists(dialog.FileName))File.Replace(stage,dialog.FileName,null);
            else File.Move(stage,dialog.FileName);
            _status.Text="تم حفظ PDF لكامل الدفعة دون إضافة حسابات إلى الراوتر.";
        }
        finally{if(File.Exists(stage))File.Delete(stage);}
    }
    private async Task PrintAsync()
    {
        if(_prepared is not { } job)return;
        if(MessageBox.Show(this,$"طباعة {job.Cards.Length:N0} كرتًا من الملف المستورد؟ راجع الباقة والورق والطابعة.",
            Title,MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        var dialog=new PrintDialog();
        var ticket=dialog.PrintTicket??new PrintTicket();
        ticket.PageMediaSize=new PageMediaSize(job.Options.Paper=="A3"?PageMediaSizeName.ISOA3:PageMediaSizeName.ISOA4);
        ticket.PageOrientation=job.Options.Orientation=="landscape"?PageOrientation.Landscape:PageOrientation.Portrait;
        dialog.PrintTicket=ticket;
        if(dialog.ShowDialog()!=true)return;
        if(!await _authorize()){ClearPreview();_status.Text="الترخيص لم يعد صالحًا؛ لم تُرسل مهمة الطباعة.";return;}
        try
        {
            dialog.PrintDocument(job.Document.DocumentPaginator,"RadiusPlus imported voucher batch");
            _status.Text="أُرسلت المهمة للطابعة؛ تحقق من خروج الورق قبل إعادة الطباعة.";
        }
        catch(Exception){_status.Text="حالة مهمة الطباعة غير مؤكدة؛ راجع قائمة انتظار Windows قبل إعادة المحاولة.";}
    }
}
