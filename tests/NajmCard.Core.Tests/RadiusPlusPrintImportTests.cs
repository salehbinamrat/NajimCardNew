using System.Text;
using ClosedXML.Excel;
using NajmCard.Core.Models;
using NajmCard.Core.Services;
using Xunit;

namespace NajmCard.Core.Tests;

public sealed class RadiusPlusPrintImportTests
{
    const string Header="code,password,voucherType,batchCode,profileName,status,sellingPrice";
    static string Temp(string ext)=>Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+ext);
    static RadiusPlusPrintBatch Csv(params string[] lines)
    {
        var path=Temp(".csv");
        try
        {
            File.WriteAllText(path,Header+"\n"+string.Join("\n",lines)+"\n",new UTF8Encoding(true));
            return RadiusPlusPrintImport.Read(path);
        }
        finally{File.Delete(path);}
    }
    const string Same="\"000123\",\"\",\"same\",\"B1\",\"باقة 200\",\"WAITING\",\"200\"";
    const string Blank="\"000124\",\"\",\"username_only\",\"B1\",\"باقة 200\",\"WAITING\",\"200\"";
    const string Different="\"000125\",\"Ab,\"\"90\",\"different\",\"B1\",\"باقة 200\",\"WAITING\",\"200\"";
    [Fact]
    public void Csv_Preserves_Leading_Zeros_Quoted_Passwords_And_Order_Without_Marking_Sent()
    {
        var batch=Csv(Same,Blank,Different);
        Assert.Equal("باقة 200",batch.Profile);
        Assert.Equal("B1",batch.BatchCode);
        Assert.Equal(new[]{"000123","000124","000125"},batch.Cards.Select(x=>x.Code));
        Assert.Equal(new[]{"000123","","Ab,\"90"},batch.Cards.Select(x=>x.Password));
        Assert.All(batch.ForRendering(),card=>
        {
            Assert.False(card.SentToRouter);Assert.Equal("EXTERNAL_PRINT_ONLY",card.DeliveryStatus);
            Assert.Equal("",card.RouterId);Assert.Equal("radiusplus",card.Service);
        });
        var style=batch.ApplyCredentialVisibility(new VoucherCardAppearance(ShowPassword:false,ShowDate:true,ShowTime:true));
        Assert.True(style.ShowPassword);Assert.False(style.ShowDate);Assert.False(style.ShowTime);
    }
    [Fact]
    public void Username_Only_Does_Not_Invent_A_Password()
    {
        var batch=Csv(Blank);
        Assert.Equal("",batch.ForRendering().Single().Password);
        Assert.False(batch.ApplyCredentialVisibility(new()).ShowPassword);
    }
    [Fact]
    public void Rejects_Entire_File_When_Duplicate_Status_Batch_Package_Or_Mode_Is_Inconsistent()
    {
        foreach(var row in new[]{Same,Blank.Replace("WAITING","SOLD"),Blank.Replace("B1","B2"),
            Blank.Replace("200\"","500\""),Blank.Replace("username_only","different"),
            Blank.Replace("\"\",\"username_only\"","\"secret\",\"username_only\"")})
            Assert.Throws<InvalidDataException>(()=>Csv(Same,row));
    }
    [Fact]
    public void Rejects_Ambiguous_Sanitized_Csv_Rather_Than_Damaging_Credentials()
    {
        Assert.Throws<InvalidDataException>(()=>Csv("000123,'=hello,different,B1,P,WAITING,200"));
    }
    [Fact]
    public void Rejects_Over_Limit_Without_Truncating()
    {
        var rows=Enumerable.Range(0,RadiusPlusPrintImport.MaxCards+1)
            .Select(i=>$"{i:D6},,username_only,B1,P,WAITING,200").ToArray();
        Assert.Throws<InvalidDataException>(()=>Csv(rows));
    }
    static void WriteWorkbook(string path,Action<IXLWorksheet> change)
    {
        using var book=new XLWorkbook();var sheet=book.AddWorksheet("الكروت");
        string[] headers=["رقم الكرت","كلمة المرور","النوع","الدفعة","الباقة","الحالة","السعر"];
        for(int i=0;i<headers.Length;i++)sheet.Cell(1,i+1).SetValue(headers[i]);
        sheet.Cell(2,1).SetValue("000100");sheet.Cell(2,2).SetValue("=A1");
        sheet.Cell(2,3).SetValue("different");sheet.Cell(2,4).SetValue("B9");
        sheet.Cell(2,5).SetValue("باقة 500");sheet.Cell(2,6).SetValue("WAITING");sheet.Cell(2,7).SetValue(500);
        change(sheet);book.SaveAs(path);
    }
    [Fact]
    public void Excel_Exact_Print_Export_Preserves_Text_And_Literal_Formula_Looking_Password()
    {
        var path=Temp(".xlsx");
        try
        {
            WriteWorkbook(path,_=>{});
            var card=RadiusPlusPrintImport.Read(path).Cards.Single();
            Assert.Equal("000100",card.Code);Assert.Equal("=A1",card.Password);
        }
        finally{File.Delete(path);}
    }
    [Fact]
    public void Excel_Rejects_Numeric_Or_Formula_Credentials()
    {
        foreach(var change in new Action<IXLWorksheet>[] {_=>_.Cell(2,1).SetValue(100),_=>_.Cell(2,2).FormulaA1="1+1"})
        {
            var path=Temp(".xlsx");
            try{WriteWorkbook(path,change);Assert.Throws<InvalidDataException>(()=>RadiusPlusPrintImport.Read(path));}
            finally{File.Delete(path);}
        }
    }
}
