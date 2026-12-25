using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Documents;
using NajmCard.Core.Models;
using NajmCard.Core.Services;
using NajmCard.Desktop.Services;
using NajmCard.Desktop.Views;
using Xunit;

namespace NajmCard.Desktop.Tests;

public sealed class RadiusPlusPrintRenderTests
{
    [Fact]
    public void Actual_Wpf_Pdf_Renders_Imported_Credentials_Without_Creating_Local_Inventory()
    {
        Exception? error=null;
        var root=Path.Combine(Path.GetTempPath(),"najm-radius-print-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var thread=new Thread(()=>
            {
                try
                {
                    using var store=new VoucherStore(root);
                    var input=Path.Combine(root,"batch.csv");
                    File.WriteAllText(input,"code,password,voucherType,batchCode,profileName,status,sellingPrice\n"+
                        "000123,,username_only,B1,P200,WAITING,200\n000456,Secret42,different,B1,P200,WAITING,200\n");
                    var batch=RadiusPlusPrintImport.Read(input);
                    var preset=new VoucherPackagePreset("192.0.2.10:8728","hotspot","P200","",60,"",6,
                        "0123456789",false,6,"abcdef",true,new CardPrintOptions(Rows:1,Columns:2),
                        new VoucherCardAppearance(NetworkTitle:"Test",ShowTitle:false,ShowProfile:false,ShowDate:false,ShowPassword:false));
                    store.SavePackagePreset(preset);
                    var choice=Assert.Single(store.ListRadiusPrintPresets());
                    Assert.Equal("P200",choice.Profile);
                    var style=batch.ApplyCredentialVisibility(choice.Appearance);
                    var method=typeof(PrintingView).GetMethod("MakeDocument",BindingFlags.Static|BindingFlags.NonPublic)!;
                    var document=(FixedDocument)method.Invoke(null,new object[]{batch.ForRendering(),choice.Print,style,false})!;
                    var output=Path.Combine(root,"output.pdf");
                    VoucherPdfExporter.Export(document,output);
                    using var pdf=UglyToad.PdfPig.PdfDocument.Open(output);
                    Assert.Equal(1,pdf.NumberOfPages);
                    var text=pdf.GetPage(1).Text;
                    Assert.Contains("000123",text);Assert.Contains("000456",text);Assert.Contains("Secret42",text);
                    Assert.Empty(store.GetVouchers());
                    Assert.Empty(store.ListPrintableBatches());
                }
                catch(Exception ex){error=ex;}
            });
            thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
            if(error is not null)throw error;
        }
        finally{Directory.Delete(root,true);}
    }
}
