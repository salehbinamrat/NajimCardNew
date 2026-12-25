using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Microsoft.VisualBasic.FileIO;
using NajmCard.Core.Models;

namespace NajmCard.Core.Services;

/// <summary>Read RadiusPlus print-job exports, not general reports or router imports.
/// Credentials stay literal; the result is an offline, non-delivery print model.</summary>
public sealed record RadiusPlusPrintCard(string Code,string Password,string VoucherType);

public sealed record RadiusPlusPrintBatch(string Profile,string BatchCode,
    IReadOnlyList<RadiusPlusPrintCard> Cards)
{
    // Only used by the shared renderer. Never mark imported cards as SENT,
    // create router identities, invent issue dates, or persist them as inventory.
    public Voucher[] ForRendering()=>Cards.Select(card=>new Voucher(card.Code,
        card.Password,Profile,BatchCode,DateTimeOffset.UnixEpoch,false,
        "radiusplus",DeliveryStatus:"EXTERNAL_PRINT_ONLY")).ToArray();

    public VoucherCardAppearance ApplyCredentialVisibility(VoucherCardAppearance appearance)=>(appearance with
    {
        ShowPassword=Cards.Any(c=>c.Password.Length>0 && c.Password!=c.Code) ||
            appearance.ShowPassword && Cards.Any(c=>c.Password.Length>0),
        ShowDate=false,ShowTime=false
    }).Validate();
}

public static class RadiusPlusPrintImport
{
    public const int MaxCards=2000;
    private const int MaxFileBytes=8*1024*1024;
    private const long MaxExpandedBytes=64L*1024*1024;
    private static readonly string[] CsvHeader=["code","password","voucherType","batchCode","profileName","status","sellingPrice"];
    private static readonly string[] ExcelHeader=["رقم الكرت","كلمة المرور","النوع","الدفعة","الباقة","الحالة","السعر"];

    public static RadiusPlusPrintBatch Read(string path)
    {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is <=0 or >MaxFileBytes)
            throw new InvalidDataException("ملف الكروت فارغ أو يتجاوز 8 ميجابايت.");
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".csv"=>ReadCsv(file),".xlsx"=>ReadExcel(file),
            _=>throw new InvalidDataException("اختر ملف Excel (.xlsx) أو CSV من طباعة حضرموت راديوس.")
        };
    }

    private static RadiusPlusPrintBatch ReadCsv(Stream stream)
    {
        using var reader=new StreamReader(stream,new UTF8Encoding(false,true),true);
        using var parser=new TextFieldParser(reader){TextFieldType=FieldType.Delimited,
            HasFieldsEnclosedInQuotes=true,TrimWhiteSpace=false};
        parser.SetDelimiters(",");
        try
        {
            CheckHeader(parser.ReadFields(),CsvHeader);
            var result=new BatchBuilder();
            while(!parser.EndOfData)
            {
                var fields=parser.ReadFields()??[];
                if(fields.Length!=CsvHeader.Length)throw InvalidRow(result.Count+2,"عدد الأعمدة غير صحيح.");
                // RadiusPlus prefixes formula-looking CSV cells with an apostrophe.
                // That is ambiguous with a literal apostrophe in the actual credential.
                // Do NOT guess or silently strip it. The Excel export is literal text.
                if(fields.Take(6).Any(value=>value.Length>=2 && value[0]=='\'' && "=+-@\t\r".Contains(value[1])))
                    throw InvalidRow(result.Count+2,"قيمة CSV ملتبسة؛ صدّر الدفعة بصيغة Excel للحفاظ على النص الأصلي.");
                result.Add(fields);
            }
            return result.Build();
        }
        catch(MalformedLineException){throw new InvalidDataException("بنية CSV غير صالحة؛ أعد التصدير من حضرموت راديوس.");}
        catch(DecoderFallbackException){throw new InvalidDataException("ترميز CSV غير صالح؛ استخدم التصدير الأصلي UTF-8.");}
    }

    private static RadiusPlusPrintBatch ReadExcel(Stream stream)
    {
        // Reject excessive ZIP expansion before the workbook parser materializes cells.
        using(var archive=new ZipArchive(stream,ZipArchiveMode.Read,true))
        {
            if(archive.Entries.Count>2048 || archive.Entries.Sum(e=>e.Length)>MaxExpandedBytes)
                throw new InvalidDataException("ملف Excel يتجاوز حدود القراءة الآمنة.");
        }
        stream.Position=0;
        using var workbook=new XLWorkbook(stream);
        if(workbook.Worksheets.Count!=1)
            throw new InvalidDataException("اختر ملف طباعة الدفعة الأصلي من راديوس، وليس تقريرًا متعدد الأوراق.");
        var sheet=workbook.Worksheet(1);
        var last=sheet.LastRowUsed()?.RowNumber()??0;
        if(last<2 || last>MaxCards+1 || (sheet.LastColumnUsed()?.ColumnNumber()??0)!=ExcelHeader.Length)
            throw new InvalidDataException($"ملف الطباعة يجب أن يحوي من 1 إلى {MaxCards} كرت بالأعمدة الأصلية.");
        string TextCell(int row,int column)
        {
            var cell=sheet.Cell(row,column);
            if(cell.HasFormula || cell.DataType is not (XLDataType.Text or XLDataType.Blank))
                throw InvalidRow(row,"يجب أن تكون بيانات الكرت نصًا أصليًا لا أرقام Excel أو صيغًا.");
            return cell.GetString();
        }
        CheckHeader(Enumerable.Range(1,ExcelHeader.Length).Select(c=>TextCell(1,c)).ToArray(),ExcelHeader);
        var result=new BatchBuilder();
        for(int row=2;row<=last;row++)
        {
            // Selling price is not a credential and is not used to rewrite template artwork.
            if(sheet.Cell(row,7).HasFormula)throw InvalidRow(row,"لا تقبل ملفات الطباعة صيغ Excel.");
            result.Add(Enumerable.Range(1,6).Select(c=>TextCell(row,c)).Append("").ToArray());
        }
        return result.Build();
    }

    private static void CheckHeader(string[]? actual,string[] expected)
    {
        if(actual is null || !actual.SequenceEqual(expected,StringComparer.Ordinal))
            throw new InvalidDataException("صيغة غير مطابقة: اختر Excel أو CSV من مهمة طباعة دفعة حضرموت راديوس، لا تقرير الكروت العام.");
    }

    private static InvalidDataException InvalidRow(int row,string reason)=>new($"السطر {row}: {reason}");

    private sealed class BatchBuilder
    {
        private readonly List<RadiusPlusPrintCard> _cards=[];
        private readonly HashSet<string> _seen=new(StringComparer.Ordinal);
        private string? _profile,_batch;
        public int Count=>_cards.Count;
        public void Add(string[] fields)
        {
            int row=Count+2;
            if(Count>=MaxCards)throw new InvalidDataException($"حد الاستيراد {MaxCards} كرت؛ صدّر الدفعة على أجزاء دون حذف أي كرت.");
            var code=fields[0];var password=fields[1];var mode=fields[2];
            var batch=fields[3];var profile=fields[4];var status=fields[5];
            static bool Valid(string value,bool required=true)=>
                (!required || value.Length>0) && value.Length<=255 &&
                value==value.Trim() && !value.Any(char.IsControl);
            if(!Valid(code)||!Valid(password,false)||!Valid(batch,false)||!Valid(profile))
                throw InvalidRow(row,"بيانات الكرت أو الباقة غير صالحة؛ لم تُعدّل أي قيمة.");
            if(status!="WAITING")throw InvalidRow(row,"تُستورد فقط كروت المخزون المتاحة للطباعة (WAITING).");
            mode=mode.Trim().ToLowerInvariant();
            switch(mode)
            {
                case "username_only": case "username-only":
                    if(password.Length!=0)throw InvalidRow(row,"كلمة مرور غير متوقعة لكرت الرقم فقط.");
                    break;
                case "same":
                    if(password.Length!=0 && password!=code)throw InvalidRow(row,"كلمة المرور لا تطابق نوع الكرت.");
                    password=code;break;
                case "different": case "user_pass": case "different_password":
                    if(password.Length==0||password==code)throw InvalidRow(row,"كلمة مرور مستقلة مفقودة أو غير مطابقة.");
                    break;
                default:throw InvalidRow(row,"نوع الكرت غير مدعوم.");
            }
            if(_profile is not null && (_profile!=profile || _batch!=batch))
                throw InvalidRow(row,"اختر دفعة واحدة من باقة واحدة حتى لا تُطبع الكروت بقالب خاطئ.");
            if(!_seen.Add(code))throw InvalidRow(row,"رقم كرت مكرر؛ أُوقف الاستيراد دون حذف أي سجل.");
            _profile=profile;_batch=batch;_cards.Add(new(code,password,mode));
        }
        public RadiusPlusPrintBatch Build()
        {
            if(_cards.Count==0)throw new InvalidDataException("لا توجد كروت للطباعة في الملف.");
            return new(_profile!,_batch!,_cards.AsReadOnly());
        }
    }
}
