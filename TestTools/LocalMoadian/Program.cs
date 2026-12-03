using System.Net.Http.Json;
using System.Text.Json;
using Prg_Moadian.CNNMANAGER;
using Prg_Moadian.FUNCTIONS;
using Prg_Moadian.Service;
using TaxCollectData.Library.Business;
using TaxCollectData.Library.Dto.Content;
using TaxCollectData.Library.Dto.Transfer;

namespace MoadianLocalTest;

/// <summary>
/// هارنس تست محلی. به سرور ساختگی moadian_mock.py وصل می‌شود و سناریوهای
/// واقعی سامانه مؤدیان را بدون نیاز به دیتابیس یا اینترنت اجرا می‌کند.
///
///   1) python TestTools\LocalMoadian\moadian_mock.py
///   2) dotnet run --project TestTools\LocalMoadian
/// </summary>
internal static class Program
{
    private const string MemoryId = "A2HGPP";
    private static string BaseUrl = "http://127.0.0.1:9090/";

    private static readonly HttpClient Control = new();
    private static TaxService _tax = null!;

    private static int _pass, _fail;
    private static readonly List<string> Failures = new();

    private static int Main(string[] args)
    {
        var connArg = args.FirstOrDefault(a => a.StartsWith("--conn=", StringComparison.OrdinalIgnoreCase));
        if (connArg != null)
            CL_CCNNMANAGER.ConnectionOverride = connArg.Substring("--conn=".Length);
        try
        {
            return RunMain(args);
        }
        finally
        {
            if (connArg != null)
                CL_CCNNMANAGER.ConnectionOverride = null;
        }
    }

    private static int RunMain(string[] args)
    {
        var urlArg = args.FirstOrDefault(a => a.StartsWith("http", StringComparison.OrdinalIgnoreCase));
        if (urlArg != null) BaseUrl = urlArg;
        if (args.Contains("--simulate-branches")) return BranchSimulation.Run(BaseUrl);
        if (args.Any(a => a.StartsWith("--sandbox-live="))) return SandboxLive.Run(args);
        if (args.Any(a => a.StartsWith("--inquiry-live="))) return InquiryLive.Run(args);
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        Banner("گروه ۱ — سریال صورتحساب (Inno)");
        G1_Serial();

        Banner("گروه ۲ — قواعد مشترک (MoadianRules)");
        G2_Rules();

        Banner("گروه ۲۰ — قفل رفتار (چیزی که کار می‌کرده دست نخورد)");
        Invariants.Run(Check);

        Banner("گروه ۲۳ — ریاضیات فرم صورتحساب اصلاحی");
        CorrectionPath.Run(Check, Console.WriteLine);

        Banner("گروه ۲۴ — دکمه ارسال مجدد فاکتور");
        try { ResendPath.Run(Check, Console.WriteLine, args.Contains("--bulk")); }
        catch (Exception ex) { Check("۲۴ اجرای گروه ارسال مجدد", false, ex.Message); }

        Banner("گروه ۲۵ — یافته‌های پژوهش سند، سنجیده با داده واقعی");
        try { SpecFindings.Run(Check, Console.WriteLine, args.Contains("--bulk")); }
        catch (Exception ex) { Check("۲۵ اجرای گروه یافته‌های سند", false, ex.Message); }

        if (!ServerAlive())
        {
            Console.WriteLine();
            Console.WriteLine($"سرور ساختگی روی {BaseUrl} بالا نیست.");
            Console.WriteLine("    python TestTools\\LocalMoadian\\moadian_mock.py");

            // رد شدن از تست‌ها «موفقیت» نیست. اگر کسی انتظار اجرای کامل داشته
            // (یعنی --bulk داده) یا آدرس را صریح مشخص کرده، این یک شکست است.
            bool expectedFull = args.Contains("--bulk") || args.Contains("--record") ||
                                urlArg != null;
            Check("۰-۱ سرور ساختگی در دسترس است", !expectedFull,
                  expectedFull ? $"تست‌های شبکه‌ای و دیتابیسی اجرا نشدند — {BaseUrl}" : "");
            if (!expectedFull)
                Console.WriteLine("  (فقط تست‌های آفلاین اجرا شد — برای اجرای کامل سرور را بالا بیاورید)");
            return Summary();
        }

        Reset();
        string key = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "test_private_key.txt")).Trim();
        _tax = new TaxService(MemoryId, key, BaseUrl);
        _tax.RequestToken();

        Banner("گروه ۳ — شماره منحصربه‌فرد مالیاتی (Taxid)");
        G3_Taxid();

        Banner("گروه ۴ — هویت خریدار");
        G4_Buyer();

        Banner("گروه ۵ — کد شعبه");
        G5_BranchCode();

        Banner("گروه ۶ — تاریخ و مهلت ارسال");
        G6_Dates();

        Banner("گروه ۷ — مبالغ و اقلام");
        G7_Amounts();

        Banner("گروه ۸ — صورتحساب ارجاعی (اصلاحی / ابطالی / برگشتی)");
        G8_References();

        Banner("گروه ۹ — زنجیره اصلاحی پلکانی");
        G9_Chain();

        Banner("گروه ۱۰ — سریال در صورتحساب ارجاعی");
        G10_ReferenceSerial();

        Banner("گروه ۱۱ — ارسال گروهی (چند بسته در یک درخواست)");
        G11_Bulk();

        Banner("گروه ۱۲ — استعلام");
        G12_Inquiry();

        Banner("گروه ۱۳ — نوع صورتحساب (اول / دوم / سوم)");
        G13_InvoiceType();

        Banner("گروه ۱۴ — روش تسویه (نقدی / نسیه / نقدی-نسیه)");
        G14_Settlement();

        Banner("گروه ۱۵ — ترکیب موضوع × نوع × روش تسویه");
        G15_Matrix();

        Banner("گروه ۲۷ — احکام واقعی سامانه از نصب «مروارید»");
        try { RealWorldRejections.Run(Check, Console.WriteLine); }
        catch (Exception ex) { Check("۲۷ اجرای گروه احکام واقعی", false, ex.Message); }

        Banner("گروه ۲۶ — شبیه‌سازی زنده روی سرور ساختگی");
        try { G26_Simulation(); }
        catch (Exception ex) { Check("۲۶ اجرای شبیه‌سازی", false, ex.Message); }

        Banner("گروه ۱۷ — سازگاری با SDK و قالب JSON روی سیم");
        WireFormat.Run(BaseUrl, Control, Check, Console.WriteLine);

        Banner("گروه ۳۵ — شبیه‌سازی کامل ماده ۹ (خارج از مهلت و سال قبل)");
        try { G35_Article9Simulation(); }
        catch (Exception ex) { Check("۳۵ اجرای گروه ماده ۹", false, ex.Message); }

        // گروه ۲۸ به سرور دوم (moadian_mock_full.py) نیاز دارد و فقط با --full=URL اجرا
        // می‌شود. TaxApiService تک‌نمونه است، پس این گروه باید *بعد* از همهٔ گروه‌هایی
        // باشد که با سرور اول کار می‌کنند.
        var fullArg = args.FirstOrDefault(a => a.StartsWith("--full=", StringComparison.Ordinal));
        if (fullArg != null)
        {
            Banner("گروه ۲۸ — چرخهٔ کامل صورتحساب روی سرور کامل (کارپوشه + کدهای EC_V02)");
            try
            {
                var fullUrl = fullArg.Substring("--full=".Length);
                var fullTax = new TaxService(MemoryId, key, fullUrl);
                fullTax.RequestToken();
                Lifecycle.Run(fullTax, fullUrl, Control, Check, Console.WriteLine);
            }
            catch (Exception ex)
            {
                Check("۲۸ اجرای گروه چرخهٔ کامل", false, ex.Message);
            }
            finally
            {
                // بقیهٔ گروه‌ها (--bulk) دوباره روی سرور اول. اگر سرور اول دیگر بالا نباشد،
                // نباید کل هارنس بی‌خلاصه از کار بیفتد — شکست ثبت می‌شود و Summary چاپ می‌شود.
                try
                {
                    _tax = new TaxService(MemoryId, key, BaseUrl);
                    _tax.RequestToken();
                }
                catch (Exception ex)
                {
                    Check("۲۸-۰ بازگشت به سرور اول پس از گروه ۲۸", false, ex.Message);
                }
            }
        }

        // گروه ۲۹ — مسیرهای واقعی ارسال روی دیتابیس ساختگی (FakeDb) و سرور کامل.
        // فقط با --e2e و --full=URL؛ فقط ساخت لینوکسی (TestTools/ShimBuild) کامل است.
        if (fullArg != null && args.Contains("--e2e"))
        {
            Banner("گروه ۲۹ — سر تا ته مسیرهای واقعی با دیتابیس ساختگی");
            try
            {
                EndToEnd.Run(fullArg.Substring("--full=".Length), Control, key, Check, Console.WriteLine);
            }
            catch (Exception ex)
            {
                Check("۲۹ اجرای گروه سر تا ته", false, ex.Message);
            }
            finally
            {
                try
                {
                    _tax = new TaxService(MemoryId, key, BaseUrl);
                    _tax.RequestToken();
                }
                catch (Exception ex)
                {
                    Check("۲۹-۰ بازگشت به سرور اول پس از گروه ۲۹", false, ex.Message);
                }
            }
        }

        if (args.Contains("--bulk"))
        {
            Banner("گروه ۱۶ — ارسال گروهی سنگین روی دیتابیس واقعی");
            try
            {
                BulkStress.Run(BaseUrl.TrimEnd('/') + "/sandbox/", Check, Console.WriteLine);
            }
            catch (Exception ex)
            {
                Check("۱۶ اجرای تست گروهی", false, ex.Message);
            }

            Banner("گروه ۲۱ و ۲۲ — مسیر ارسال تکی و مقایسه‌اش با گروهی");
            try
            {
                SinglePath.Run(BaseUrl.TrimEnd('/') + "/sandbox/", Control, Check, Console.WriteLine);
            }
            catch (Exception ex)
            {
                Check("۲۱ اجرای تست مسیر تکی", false, ex.Message);
            }

            Banner("گروه ۳۰ و ۳۱ — ارسال تکی، گروهی و استعلامِ بدون پنجره (سرور سفیر)");
            try
            {
                HeadlessPath.Run(BaseUrl.TrimEnd('/') + "/sandbox/", Control, Check, Console.WriteLine);
            }
            catch (Exception ex)
            {
                Check("۳۰ اجرای تست ارسال بی‌پنجره", false, ex.Message);
            }

            Banner("گروه ۳۴ — پنجرهٔ پیگیری و استعلام: گرید، EXPIRED، UNKNOWN با uid");
            try
            {
                TrackingWindow.Run(BaseUrl.TrimEnd('/') + "/sandbox/", Control, Check, Console.WriteLine);
            }
            catch (Exception ex)
            {
                Check("۳۴ اجرای تست پنجرهٔ پیگیری", false, ex.Message);
            }

            Banner("گروه ۱۹ — تثبیت رفتار (Golden)");
            try
            {
                Golden.Run(BaseUrl.TrimEnd('/') + "/sandbox/", Control,
                           args.Contains("--record"), Check, Console.WriteLine);
            }
            catch (Exception ex)
            {
                Check("۱۹ اجرای تست تثبیت رفتار", false, ex.Message);
            }

            Banner("گروه ۱۸ — دو محصول: MrCorrect و DenaFaraz");
            try
            {
                TwoProducts.Run(BaseUrl.TrimEnd('/') + "/sandbox/", Check, Console.WriteLine);
            }
            catch (Exception ex)
            {
                Check("۱۸ اجرای تست دو محصول", false, ex.Message);
            }
        }

        return Summary();
    }

    // ================================================================ گروه ۱

    private static void G1_Serial()
    {
        var fn = new CL_FUNTIONS();

        var seen = new Dictionary<string, long>();
        long collisions = 0, first = -1;
        for (long n = 0; n <= 2_000_000; n++)
        {
            string inno = fn.GenerateFixedLengthInno("1405", n);
            if (seen.ContainsKey(inno)) { collisions++; if (first < 0) first = n; }
            else seen[inno] = n;
        }
        Check("۱-۱ سریال ۰ تا ۲٬۰۰۰٬۰۰۰ بدون هیچ تداخلی",
              collisions == 0, collisions == 0 ? "" : $"{collisions} تداخل، اولین در {first}");

        Check("۱-۲ همه سریال‌ها دقیقا ۱۰ کاراکترند",
              seen.Keys.All(k => k.Length == 10));

        Check("۱-۳ صفر → 1405000000", fn.GenerateFixedLengthInno("1405", 0) == "1405000000");
        Check("۱-۴ مرز ده‌دهی ۹۹۹٬۹۹۹ → 1405999999",
              fn.GenerateFixedLengthInno("1405", 999_999) == "1405999999");
        Check("۱-۵ اولین هگز ۱٬۰۰۰٬۰۰۰ → 1405A00000",
              fn.GenerateFixedLengthInno("1405", 1_000_000) == "1405A00000");
        Check("۱-۶ آخرین ظرفیت ۷٬۲۹۱٬۴۵۵ → 1405FFFFFF",
              fn.GenerateFixedLengthInno("1405", 7_291_455) == "1405FFFFFF");

        bool threw = false;
        try { fn.GenerateFixedLengthInno("1405", 7_291_456); }
        catch { threw = true; }
        Check("۱-۷ فراتر از ظرفیت، خطای روشن می‌دهد (سکوت نمی‌کند)", threw);

        Check("۱-۸ سال در چهار کاراکتر اول می‌ماند",
              fn.GenerateFixedLengthInno("1406", 5).StartsWith("1406"));
    }

    // ================================================================ گروه ۲

    private static void G2_Rules()
    {
        // --- ValidateBuyer : معافیت‌ها
        Check("۲-۱ صورتحساب نوع دوم (inty=2) از کنترل خریدار معاف است",
              MoadianRules.ValidateBuyer(2, 1, 2, null, null, null, out _));
        Check("۲-۲ صورتحساب نوع سوم (inty=3) معاف است",
              MoadianRules.ValidateBuyer(3, 1, 2, null, null, null, out _));
        Check("۲-۳ الگوی صادرات (inp=7) معاف است",
              MoadianRules.ValidateBuyer(1, 7, 2, null, null, null, out _));
        Check("۲-۴ الگوی بورس (inp=11) معاف است",
              MoadianRules.ValidateBuyer(1, 11, 2, null, null, null, out _));

        // --- ValidateBuyer : شماره اقتصادی
        Check("۲-۵ حقیقی با شماره اقتصادی ۱۴ رقمی",
              MoadianRules.ValidateBuyer(1, 1, 1, "12345678901234", null, null, out _));
        Check("۲-۶ حقوقی با شماره اقتصادی ۱۱ رقمی",
              MoadianRules.ValidateBuyer(1, 1, 2, "12345678901", null, null, out _));
        Check("۲-۷ مشارکت مدنی با شماره اقتصادی ۱۱ رقمی",
              MoadianRules.ValidateBuyer(1, 1, 3, "12345678901", null, null, out _));
        Check("۲-۸ اتباع غیرایرانی با شماره اقتصادی ۱۴ رقمی",
              MoadianRules.ValidateBuyer(1, 1, 4, "12345678901234", null, null, out _));
        Check("۲-۹ حقوقی با ۱۰ رقم رد می‌شود",
              !MoadianRules.ValidateBuyer(1, 1, 2, "1234567890", null, null, out _));
        Check("۲-۱۰ حقیقی با ۱۱ رقم رد می‌شود",
              !MoadianRules.ValidateBuyer(1, 1, 1, "12345678901", null, null, out _));
        Check("۲-۱۱ شماره اقتصادی با حرف رد می‌شود",
              !MoadianRules.ValidateBuyer(1, 1, 2, "1234567890A", null, null, out _));

        // --- ValidateBuyer : مسیر دوم (شماره ملی / کد فراگیر + کد پستی)
        Check("۲-۱۲ حقیقی با شماره ملی ۱۰ رقمی و کد پستی",
              MoadianRules.ValidateBuyer(1, 1, 1, null, "1234567890", "1234567890", out _));
        Check("۲-۱۳ اتباع با کد فراگیر ۱۲ رقمی و کد پستی",
              MoadianRules.ValidateBuyer(1, 1, 4, null, "123456789012", "1234567890", out _));
        Check("۲-۱۴ حقیقی با شماره ملی ولی بدون کد پستی رد می‌شود",
              !MoadianRules.ValidateBuyer(1, 1, 1, null, "1234567890", null, out _));
        Check("۲-۱۵ اتباع با کد فراگیر ۱۰ رقمی رد می‌شود",
              !MoadianRules.ValidateBuyer(1, 1, 4, null, "1234567890", "1234567890", out _));
        Check("۲-۱۶ حقوقی بدون شماره اقتصادی رد می‌شود (مسیر دوم ندارد)",
              !MoadianRules.ValidateBuyer(1, 1, 2, null, "12345678901", "1234567890", out _));
        Check("۲-۱۷ نوع شخص نامعتبر (tob=5) رد می‌شود",
              !MoadianRules.ValidateBuyer(1, 1, 5, "12345678901", null, null, out _));
        Check("۲-۱۸ پیام خطا خالی نیست",
              !MoadianRules.ValidateBuyer(1, 1, 2, "123", null, null, out var msg) &&
              !string.IsNullOrWhiteSpace(msg));

        // --- ExpectedBidLength
        Check("۲-۱۹ طول شناسه: حقیقی ۱۰", MoadianRules.ExpectedBidLength(1) == 10);
        Check("۲-۲۰ طول شناسه: حقوقی ۱۱", MoadianRules.ExpectedBidLength(2) == 11);
        Check("۲-۲۱ طول شناسه: مشارکت مدنی ۱۱", MoadianRules.ExpectedBidLength(3) == 11);
        Check("۲-۲۲ طول شناسه: اتباع ۱۲", MoadianRules.ExpectedBidLength(4) == 12);

        // --- SanitizeBid
        Check("۲-۲۳ شناسه ملی درست عبور می‌کند",
              MoadianRules.SanitizeBid(2, "12345678901") == "12345678901");
        Check("۲-۲۴ شناسه ملی با طول غلط حذف می‌شود",
              MoadianRules.SanitizeBid(2, "1234567890") == null);
        Check("۲-۲۵ شناسه ملی غیرعددی حذف می‌شود",
              MoadianRules.SanitizeBid(2, "1234567890X") == null);
        Check("۲-۲۶ مقدار خالی null می‌ماند",
              MoadianRules.SanitizeBid(2, "   ") == null);

        // --- NormalizeBranchCode
        Check("۲-۲۷ کد شعبه ۴ رقمی دست‌نخورده", MoadianRules.NormalizeBranchCode("0123") == "0123");
        Check("۲-۲۸ کد شعبه کوتاه صفر می‌گیرد", MoadianRules.NormalizeBranchCode("12") == "0012");
        Check("۲-۲۹ کد شعبه تک‌رقمی → 0007", MoadianRules.NormalizeBranchCode("7") == "0007");
        Check("۲-۳۰ کد شعبه بلند null می‌شود", MoadianRules.NormalizeBranchCode("12345") == null);
        Check("۲-۳۱ کد شعبه غیرعددی null می‌شود", MoadianRules.NormalizeBranchCode("12a4") == null);
        Check("۲-۳۲ کد شعبه خالی null می‌ماند", MoadianRules.NormalizeBranchCode("") == null);

        // --- ماده ۹ / مهلت ارسال
        Check("۲-۳۳ فاکتور امروز موضوع ماده ۹ نیست",
              !MoadianRules.IsArticle9(DateTime.Now, DateTime.Now));
        Check("۲-۳۴ فاکتور ۱۱ روزه هنوز در مهلت است",
              !MoadianRules.IsArticle9(DateTime.Now.AddDays(-11), DateTime.Now));
        Check("۲-۳۵ فاکتور ۴۰ روزه موضوع ماده ۹ است",
              MoadianRules.IsArticle9(DateTime.Now.AddDays(-40), DateTime.Now));
        Check("۲-۳۶ مهلت قابل تنظیم است (هاردکد نیست)",
              MoadianRules.SendDeadlineDays > 0);
        Check("۲-۳۷ ماده ۹ خودکار خاموش است (Insr همیشه null)",
              MoadianRules.ResolveInsr(DateTime.Now.AddDays(-90), DateTime.Now) == null);

        // --- مبنای تسویه (FAQ ص۳۱ س۱۰-۵ : cap = tbill - tvam - todam)
        Check("۲-۳۸ مبنای تسویه = کل منهای مالیات و عوارض",
              MoadianRules.SettlementBase(1_000_000m, 90_000m, 10_000m) == 900_000m);
        Check("۲-۳۹ بدون مالیات، مبنا برابر مبلغ کل است",
              MoadianRules.SettlementBase(500_000m, 0m, 0m) == 500_000m);
        Check("۲-۴۰ نتیجه منفی به صفر بریده می‌شود",
              MoadianRules.SettlementBase(100m, 500m, 0m) == 0m);

        // --- تاریخ سفارشی ارسال گروهی
        bool P(string? t, out string ymd) => MoadianRules.TryParseShamsiDate(t, out ymd, out _);
        Check("۲-۴۱ تاریخ سفارشی ۱۴۰۵/۰۷/۰۹ پذیرفته می‌شود",
              P("1405/07/09", out var a1) && a1 == "14050709", a1);
        Check("۲-۴۲ تاریخ سفارشی بدون صفر (1405/7/9) هم همان تاریخ است، نه ماه ۷۹",
              P("1405/7/9", out var a2) && a2 == "14050709", a2);
        Check("۲-۴۳ تاریخ سفارشی هشت‌رقمی پذیرفته می‌شود",
              P(" 14050709 ", out var a3) && a3 == "14050709", a3);
        Check("۲-۴۴ تاریخ سفارشی خالی، ماه ۱۳، روز ۳۲ یا متن نامعتبر رد می‌شود",
              !P("", out _) && !P(null, out _) && !P("1405/13/01", out _) && !P("1405/07/32", out _)
              && !P("1405/07/09x", out _) && !P("140579", out _) && !P("1405/07", out _));
        Check("۲-۴۶ تاریخ سفارشی با رقم فارسی یا جداکنندهٔ «-» هم پذیرفته می‌شود",
              P("۱۴۰۵/۰۷/۰۹", out var a4) && a4 == "14050709" && P("1405-7-9", out var a5) && a5 == "14050709", a4);
        Check("۲-۴۵ روز ۳۱ در نیمهٔ دوم سال رد می‌شود (مهر ۳۰ روزه است)",
              !P("1405/07/31", out _) && P("1405/06/31", out _));

        G2_IdentityWarnings();
    }

    // ================================================================
    // صورتحساب ارجاعی‌ای که چیزِ غیرقابل‌اصلاح را عوض می‌کند.
    //
    // متن‌های هشدار زیر ساختگی نیستند؛ عیناً از ستون TheWarning ِ دو دیتابیس واقعی
    // برداشته شده‌اند و هر سه سند وضعیت SUCCESS دارند:
    //   • آبادیس، حواله ۱۰۵۴، اصلاحی A11DPG05105002600DFF05 — نوع ۲ را به ۱ با خریدار
    //     تبدیل می‌کرد؛ سامانه نپذیرفت (مشکل واقعی، گزارش مشتری).
    //   • یزدسپار، اصلاحی A11X6O05108000290F59E4 — نوع و خریدار عیناً برابر مرجع؛ سالم.
    //   • آبادیس، ابطالی A11DPG050F50005EA77378 — سالم.
    //
    // درس اصلی (۲-۵۰): هر سه همان هشدارهای «نوع صورتحساب» و «شماره اقتصادی خریدار
    // خارج از الگو» را دارند. متن هشدار به‌تنهایی مشکل را جدا نمی‌کند؛ فقط مقایسه با
    // مرجع جدا می‌کند. نسخهٔ اول این کد روی متن هشدار تصمیم می‌گرفت و روی هر اصلاحی و
    // ابطالیِ سالمی پیام بی‌جا می‌داد (یزدسپار ۱۸ اصلاحی، دو دیتابیس ۲۶۲ ابطالی).
    // ================================================================
    private static void G2_IdentityWarnings()
    {
        const string warn1054 =
            "14800 | فیلد «سایر اطلاعات تکمیلی (EXTENSION)» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14003 | فیلد «تاریخ و زمان ثبت صورتحساب» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14007 | فیلد «الگوی صورتحساب» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14004 | فیلد «نوع صورتحساب» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "1300501 | مقدار فیلد «سریال صورتحساب» با اطلاعات سامانه منطبق نیست.," +
            "14018 | فیلد «شماره پروانه گمرکی» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14028 | فیلد «روش تسویه» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14012 | فیلد «شماره اقتصادی خریدار» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14010 | فیلد «نوع شخص خریدار» در الگوی صورتحساب ارسالی خارج از الگو است.";

        const string warnYazdHealthyCorrection =
            "14800 | فیلد «سایر اطلاعات تکمیلی (EXTENSION)» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14054 | فیلد «حق‌العمل» در قلم کالای «1» صورتحساب در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14029 | فیلد «مبلغ پرداختی نقدی(C)» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14003 | فیلد «تاریخ و زمان ثبت صورتحساب» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14007 | فیلد «الگوی صورتحساب» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14004 | فیلد «نوع صورتحساب» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "1300501 | مقدار فیلد «سریال صورتحساب» با اطلاعات سامانه منطبق نیست.," +
            "14030 | فیلد «مبلغ پرداختی نسیه(CR)» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14012 | فیلد «شماره اقتصادی خریدار» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14010 | فیلد «نوع شخص خریدار» در الگوی صورتحساب ارسالی خارج از الگو است.";

        // صورتحساب اصلیِ حواله ۱۰۵۴ (A11DPG050F40008006B4B0)؛ هیچ فیلد هویتی‌ای در هشدارهایش نیست.
        const string warnOriginal =
            "14800 | فیلد «سایر اطلاعات تکمیلی (EXTENSION)» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14054 | فیلد «حق‌العمل» در قلم کالای «1» صورتحساب در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14021 | فیلد «شماره اشتراک/ شناسه قبض بهره بردار» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "14003 | فیلد «تاریخ و زمان ثبت صورتحساب» در الگوی صورتحساب ارسالی خارج از الگو است.," +
            "1300501 | مقدار فیلد «سریال صورتحساب» با اطلاعات سامانه منطبق نیست.," +
            "14028 | فیلد «روش تسویه» در الگوی صورتحساب ارسالی خارج از الگو است.";

        // --- خواندن هشدار (فقط تجزیه؛ تصمیم جای دیگری است)
        bool hit = MoadianRules.WarnsIdentityDiscarded(warn1054, out var dropped);
        Check("۲-۴۷ تجزیهٔ هشدار: هر چهار فیلدِ نگرفته‌شده با نام دقیق پیدا می‌شوند",
              hit && dropped.Count == 4 &&
              dropped.Contains("نوع صورتحساب") && dropped.Contains("الگوی صورتحساب") &&
              dropped.Contains("شماره اقتصادی خریدار") && dropped.Contains("نوع شخص خریدار"),
              $"{dropped.Count}: {string.Join(" / ", dropped)}");

        // تله: متن *هر* هشدار عبارت «در الگوی صورتحساب ارسالی» را دارد. جستجو در کل متن
        // به‌جای نام فیلدِ داخل «...» این را قرمز می‌کند.
        Check("۲-۴۸ تجزیهٔ هشدار: هشدارهای صورتحساب اصلی، هویتی حساب نمی‌شوند",
              !MoadianRules.WarnsIdentityDiscarded(warnOriginal, out var d2), string.Join(" / ", d2));

        Check("۲-۴۹ تجزیهٔ هشدار: خالی، null و هشدار بی‌ربط چیزی پیدا نمی‌کنند",
              !MoadianRules.WarnsIdentityDiscarded(null, out _) &&
              !MoadianRules.WarnsIdentityDiscarded("", out _) &&
              !MoadianRules.WarnsIdentityDiscarded("1300501 | مقدار فیلد «سریال صورتحساب» با اطلاعات سامانه منطبق نیست.", out _));

        // --- درس اصلی
        Check("۲-۵۰ اصلاحیِ سالم یزدسپار همان هشدارهای هویتی ِ حواله ۱۰۵۴ را دارد (پس متن هشدار کافی نیست)",
              MoadianRules.WarnsIdentityDiscarded(warnYazdHealthyCorrection, out var d3) &&
              d3.Contains("نوع صورتحساب") && d3.Contains("شماره اقتصادی خریدار"));

        // --- تصمیم بعد از ارسال: CheckIgnoredReferenceChanges
        Check("۲-۵۱ حواله ۱۰۵۴: اصلاحیِ نوع ۲ ← ۱ با خریدار، «موفق» ولی بی‌اثر — پیام می‌گیرد",
              MoadianRules.CheckIgnoredReferenceChanges(
                  2, warn1054,
                  1, 1, "61385341333", null, null,
                  2, 1, "", null, null, out var msg1054) &&
              msg1054.Contains("نوع صورتحساب") && msg1054.Contains("شماره اقتصادی خریدار") &&
              msg1054.Contains("نوع دوم") && msg1054.Contains("ابطال"));

        Check("۲-۵۲ اصلاحیِ سالم یزدسپار با همان هشدارها پیام نمی‌گیرد",
              !MoadianRules.CheckIgnoredReferenceChanges(
                  2, warnYazdHealthyCorrection,
                  1, 1, "10530292288", null, null,
                  1, 1, "10530292288", null, null, out _));

        Check("۲-۵۳ ابطالی (ins=3) هرگز پیام نمی‌گیرد، حتی با تفاوت و هشدار",
              !MoadianRules.CheckIgnoredReferenceChanges(
                  3, warn1054,
                  1, 1, "61385341333", null, null,
                  2, 1, "", null, null, out _));

        Check("۲-۵۴ صورتحساب اصلی (ins=1) با هشدار هویتی پیام نمی‌گیرد — شاهدی برای معنایش نداریم",
              !MoadianRules.CheckIgnoredReferenceChanges(
                  1, warn1054,
                  1, 1, "61385341333", null, null,
                  2, 1, "", null, null, out _));

        Check("۲-۵۵ اگر سامانه روزی تغییر را بپذیرد (هشدار هویتی نباشد)، پیام بی‌جا نمی‌دهیم",
              !MoadianRules.CheckIgnoredReferenceChanges(
                  2, warnOriginal,
                  1, 1, "61385341333", null, null,
                  2, 1, "", null, null, out _));

        // --- هشدار پیش از ارسال: ValidateReferenceConsistency
        Check("۲-۵۶ پیش از ارسال: اصلاحیِ نوع ۲ ← ۱ با خریدار هشدار می‌گیرد و هر دو راه را می‌گوید",
              !MoadianRules.ValidateReferenceConsistency(
                  2, 1, 1, "61385341333", null, null,
                     2, 1, "", null, null, out var pre) &&
              pre.Contains("نوع صورتحساب") && pre.Contains("ابطال") && pre.Contains("ادامه دهید"));

        Check("۲-۵۷ پیش از ارسال: اصلاحیِ بدون تفاوت هشدار نمی‌گیرد",
              MoadianRules.ValidateReferenceConsistency(
                  2, 1, 1, "10530292288", null, null,
                     1, 1, "10530292288", null, null, out _));

        // TAXDTL برای Tinb ِ خالی رشتهٔ تهی می‌نویسد نه NULL.
        Check("۲-۵۸ پیش از ارسال: رشتهٔ تهی، فاصله و null یکی حساب می‌شوند",
              MoadianRules.ValidateReferenceConsistency(
                  2, 2, 1, null, null, null,
                     2, 1, "", "", "  ", out _));

        Check("۲-۵۹ پیش از ارسال: ابطالی معاف است، برگشت از فروش مثل اصلاحی کنترل می‌شود",
              MoadianRules.ValidateReferenceConsistency(
                  3, 1, 1, "61385341333", null, null, 2, 1, "", null, null, out _) &&
              !MoadianRules.ValidateReferenceConsistency(
                  4, 1, 1, "61385341333", null, null, 2, 1, "", null, null, out _));

        // --- خریدار «حقیقی» با نشانهٔ حقوقی (یزدسپار، حوالهٔ ۱۰۲۴۲، ۱۴۰۵/۰۸/۱۹) ---
        // ValidateBuyer این را رد نمی‌کند: ۱۴ رقم برای حقیقی طول درستی است.
        const string sahel = "شرکت ساحل پروتئین شرق منطقه آزادچابهار (سهامی خاص)PSC";
        Check("۲-۶۰ حوالهٔ ۱۰۲۴۲: طول شماره اقتصادی برای حقیقی درست است و ValidateBuyer ایرادی نمی‌گیرد",
              MoadianRules.ValidateBuyer(1, 1, 1, "14014347496364", null, null, out _));
        Check("۲-۶۱ حوالهٔ ۱۰۲۴۲: حقیقی با شناسهٔ ملی ۱۱ رقمی و نام «شرکت … سهامی» هشدار می‌گیرد",
              MoadianRules.LooksLikeLegalEntity(1, "14014347496", sahel, out var w61) &&
              w61.Contains("14014347496") && w61.Contains("شرکت") && w61.Contains("عدم نیاز به واکنش"));
        Check("۲-۶۲ هر نشانه به‌تنهایی کافی است: فقط شناسهٔ ۱۱ رقمی، یا فقط نام شرکتی",
              MoadianRules.LooksLikeLegalEntity(1, "10860013723", "صنایع شیر دهنگ", out _) &&
              MoadianRules.LooksLikeLegalEntity(1, "", "شرکت صنعت و معدن یزد یوتاب", out _));
        Check("۲-۶۳ حقیقیِ عادی (کد ملی ۱۰ رقمی، نام شخص) و هر نوع شخص دیگر هشدار نمی‌گیرد",
              !MoadianRules.LooksLikeLegalEntity(1, "3071799578", "آقای علی قنبری", out _) &&
              !MoadianRules.LooksLikeLegalEntity(1, null, null, out _) &&
              !MoadianRules.LooksLikeLegalEntity(2, "14014347496", sahel, out _) &&
              !MoadianRules.LooksLikeLegalEntity(4, "14014347496", sahel, out _));
    }

    // ================================================================ گروه ۳

    private static void G3_Taxid()
    {
        var inv = NewInvoice(ins: 1);
        Check("۳-۱ شماره مالیاتی دقیقا ۲۲ کاراکتر است", inv.Taxid!.Length == 22, inv.Taxid);
        Check("۳-۲ با شناسه حافظه شروع می‌شود", inv.Taxid!.StartsWith(MemoryId), inv.Taxid);

        var r = Send(inv, "اصلی سالم");
        Check("۳-۳ صورتحساب سالم پذیرفته می‌شود", r.Ok, r.Codes);

        var dup = NewInvoice(ins: 1);
        dup.Taxid = inv.Taxid;
        var r2 = Send(dup, "همان شماره مالیاتی");
        Check("۳-۴ شماره مالیاتی تکراری با 0300101 رد می‌شود",
              !r2.Ok && r2.Codes.Contains("0300101"), r2.Codes);

        var bad = NewInvoice(ins: 1);
        bad.Taxid = "SHORT123";
        var r3 = Send(bad, "شماره مالیاتی کوتاه");
        Check("۳-۵ شماره مالیاتی با طول غلط با 0300101 رد می‌شود",
              !r3.Ok && r3.Codes.Contains("0300101"), r3.Codes);

        var a = _tax.RequestTaxId(MemoryId, DateTime.Now);
        var b = _tax.RequestTaxId(MemoryId, DateTime.Now);
        Check("۳-۶ دو فراخوانی پشت‌سرهم شماره یکسان نمی‌دهند (رفع 0300101 پس از ابطالی)",
              a != b, $"{a} / {b}");
    }

    // ================================================================ گروه ۴

    private static void G4_Buyer()
    {
        var cases = new (int tob, string tinb, string bid, string bpc, bool expectOk, string label)[]
        {
            (1, "12345678901234", null, null, true,  "حقیقی با شماره اقتصادی ۱۴ رقمی"),
            (2, "12345678901",    null, null, true,  "حقوقی با شماره اقتصادی ۱۱ رقمی"),
            (3, "12345678901",    null, null, true,  "مشارکت مدنی با ۱۱ رقم"),
            (4, "12345678901234", null, null, true,  "اتباع غیرایرانی با ۱۴ رقم"),
            (2, "1234567890",     null, null, false, "حقوقی با ۱۰ رقم"),
            (1, "12345678901",    null, null, false, "حقیقی با ۱۱ رقم"),
            (1, null, "1234567890",   "1234567890", true,  "حقیقی با شماره ملی + کد پستی"),
            (4, null, "123456789012", "1234567890", true,  "اتباع با کد فراگیر + کد پستی"),
            (4, null, "1234567890",   "1234567890", false, "اتباع با کد فراگیر ۱۰ رقمی"),
        };

        int i = 1;
        foreach (var c in cases)
        {
            var inv = NewInvoice(ins: 1);
            inv.Tob = c.tob; inv.Tinb = c.tinb; inv.Bid = c.bid; inv.Bpc = c.bpc;
            var r = Send(inv, c.label);
            Check($"۴-{Fa(i++)} {c.label} → {(c.expectOk ? "پذیرفته" : "رد")}",
                  r.Ok == c.expectOk, r.Codes);
        }

        var exp = NewInvoice(ins: 1);
        exp.Inp = 7; exp.Tinb = null; exp.Tob = 2;
        var re = Send(exp, "صادرات بدون شماره اقتصادی");
        Check($"۴-{Fa(i++)} الگوی صادرات بدون شماره اقتصادی پذیرفته می‌شود", re.Ok, re.Codes);

        var bad = NewInvoice(ins: 1);
        bad.Tob = 5;
        var rb = Send(bad, "نوع شخص نامعتبر");
        Check($"۴-{Fa(i)} نوع شخص خریدار نامعتبر رد می‌شود", !rb.Ok, rb.Codes);
    }

    // ================================================================ گروه ۵

    private static void G5_BranchCode()
    {
        var bad = NewInvoice(ins: 1); bad.Bbc = "123";
        var r = Send(bad, "کد شعبه ۳ رقمی");
        Check("۵-۱ کد شعبه ۳ رقمی با 0101504 رد می‌شود",
              !r.Ok && r.Codes.Contains("0101504"), r.Codes);

        var fixedUp = NewInvoice(ins: 1);
        fixedUp.Bbc = MoadianRules.NormalizeBranchCode("123");
        var r2 = Send(fixedUp, "پس از نرمال‌سازی");
        Check("۵-۲ همان کد پس از NormalizeBranchCode پذیرفته می‌شود", r2.Ok, r2.Codes);

        var dropped = NewInvoice(ins: 1);
        dropped.Bbc = MoadianRules.NormalizeBranchCode("12345");
        var r3 = Send(dropped, "کد شعبه بلند حذف‌شده");
        Check("۵-۳ کد شعبه غیرقابل‌اصلاح حذف می‌شود و صورتحساب می‌رود", r3.Ok, r3.Codes);

        var ok4 = NewInvoice(ins: 1); ok4.Bbc = "0042";
        var r4 = Send(ok4, "کد شعبه ۴ رقمی");
        Check("۵-۴ کد شعبه ۴ رقمی پذیرفته می‌شود", r4.Ok, r4.Codes);
    }

    // ================================================================ گروه ۶

    private static void G6_Dates()
    {
        var today = Send(NewInvoice(ins: 1), "امروز");
        Check("۶-۱ صورتحساب امروز پذیرفته می‌شود", today.Ok, today.Codes);

        var d5 = Send(NewInvoice(ins: 1, issuedAt: DateTime.Now.AddDays(-5)), "۵ روز پیش");
        Check("۶-۲ صورتحساب ۵ روزه پذیرفته می‌شود", d5.Ok, d5.Codes);

        var d40 = Send(NewInvoice(ins: 1, issuedAt: DateTime.Now.AddDays(-40)), "۴۰ روز پیش");
        Check("۶-۳ صورتحساب ۴۰ روزه با 0200201 رد می‌شود",
              !d40.Ok && d40.Codes.Contains("0200201"), d40.Codes);

        var future = Send(NewInvoice(ins: 1, issuedAt: DateTime.Now.AddDays(5)), "۵ روز آینده");
        Check("۶-۴ تاریخ آینده با 0200201 رد می‌شود",
              !future.Ok && future.Codes.Contains("0200201"), future.Codes);

        var inv = NewInvoice(ins: 1);
        var back = DateTimeOffset.FromUnixTimeMilliseconds(inv.Indatim)
                                 .ToOffset(new TimeSpan(3, 30, 0)).DateTime;
        Check("۶-۵ تبدیل تاریخ رفت‌وبرگشت درست است (آفست ۳:۳۰ ایران)",
              Math.Abs((back - DateTime.Now).TotalMinutes) < 2, back.ToString("s"));
    }

    // ================================================================ گروه ۷

    private static void G7_Amounts()
    {
        var ok = Send(NewInvoice(ins: 1), "مبالغ سازگار");
        Check("۷-۱ مبالغ سازگار پذیرفته می‌شود", ok.Ok, ok.Codes);

        var bad = NewInvoice(ins: 1);
        bad.Tbill = 9_999_999;                       // با اقلام نمی‌خواند
        var r = Send(bad, "مبلغ کل ناسازگار با اقلام");
        Check("۷-۲ ناسازگاری مبلغ کل با اقلام با 0102705 رد می‌شود",
              !r.Ok && r.Codes.Contains("0102705"), r.Codes);

        var badSstid = NewInvoice(ins: 1);
        var r2 = Send(badSstid, "شناسه کالای نامعتبر", bodyMutator: b => b.Sstid = "12");
        Check("۷-۳ شناسه کالای نامعتبر با 0103301 رد می‌شود",
              !r2.Ok && r2.Codes.Contains("0103301"), r2.Codes);

        var multi = NewInvoice(ins: 1);
        multi.Tbill = 2_180_000; multi.Tvam = 180_000;
        multi.Tprdis = 2_000_000; multi.Tadis = 2_000_000;
        var r3 = SendMulti(multi, 2, "دو قلم کالا");
        Check("۷-۴ صورتحساب دو قلمی با مجموع درست پذیرفته می‌شود", r3.Ok, r3.Codes);
    }

    // ================================================================ گروه ۸

    private static void G8_References()
    {
        // ins=1 نباید مرجع داشته باشد
        var wrong = NewInvoice(ins: 1, irtaxid: "A2HGPP050E0000000000AB");
        var rw = Send(wrong, "اصلی با مرجع");
        Check("۸-۱ صورتحساب اصلی با مرجع رد می‌شود", !rw.Ok, rw.Codes);

        // ins=2 بدون مرجع
        var noRef = NewInvoice(ins: 2);
        var rn = Send(noRef, "اصلاحی بدون مرجع");
        Check("۸-۲ اصلاحی بدون مرجع با 0300601 رد می‌شود",
              !rn.Ok && rn.Codes.Contains("0300601"), rn.Codes);

        // مرجع ناموجود
        var ghost = NewInvoice(ins: 2, irtaxid: "A2HGPP050E9999999999ZZ");
        var rg = Send(ghost, "اصلاحی با مرجع ناموجود");
        Check("۸-۳ مرجع ناموجود با 0300601 رد می‌شود",
              !rg.Ok && rg.Codes.Contains("0300601"), rg.Codes);

        // ins نامعتبر
        var badIns = NewInvoice(ins: 9);
        var rb = Send(badIns, "موضوع صورتحساب = ۹");
        Check("۸-۴ موضوع صورتحساب نامعتبر رد می‌شود", !rb.Ok, rb.Codes);

        // برگشتی روی مرجع تاییدشده
        var baseInv = NewInvoice(ins: 1);
        Send(baseInv, "اصلی برای برگشتی");
        SetStatus(baseInv.Taxid!, "CONFIRMED");
        var ret = NewInvoice(ins: 4, irtaxid: baseInv.Taxid, inno: baseInv.Inno);
        var rr = Send(ret, "برگشتی");
        Check("۸-۵ صورتحساب برگشتی روی مرجع تاییدشده پذیرفته می‌شود", rr.Ok, rr.Codes);

        // ابطالی
        var cancelBase = NewInvoice(ins: 1);
        Send(cancelBase, "اصلی برای ابطال");
        SetStatus(cancelBase.Taxid!, "CONFIRMED");
        var cancel = NewInvoice(ins: 3, irtaxid: cancelBase.Taxid, inno: cancelBase.Inno);
        var rc = Send(cancel, "ابطالی");
        Check("۸-۶ ابطالی روی مرجع تاییدشده پذیرفته می‌شود", rc.Ok, rc.Codes);

        // اصلاحی روی صورتحساب ابطال‌شده
        var afterCancel = NewInvoice(ins: 2, irtaxid: cancelBase.Taxid, inno: cancelBase.Inno);
        var rac = Send(afterCancel, "اصلاحی روی صورتحساب ابطال‌شده");
        Check("۸-۷ اصلاحی روی صورتحساب ابطال‌شده با 0300601 رد می‌شود",
              !rac.Ok && rac.Codes.Contains("0300601"), rac.Codes);

        // وضعیت‌های مجاز مرجع
        foreach (var status in new[] { "SYSTEM_CONFIRMED", "NO_REACTION_NEEDED" })
        {
            var b = NewInvoice(ins: 1);
            Send(b, "اصلی (" + status + ")");
            SetStatus(b.Taxid!, status);
            var c = NewInvoice(ins: 2, irtaxid: b.Taxid, inno: b.Inno);
            var rs = Send(c, "اصلاحی روی مرجع " + status);
            Check($"۸-{Fa(status == "SYSTEM_CONFIRMED" ? 8 : 9)} مرجع با وضعیت {status} پذیرفته می‌شود",
                  rs.Ok, rs.Codes);
        }

        // مرجع ردشده
        var rej = NewInvoice(ins: 1);
        Send(rej, "اصلی (ردشده توسط خریدار)");
        SetStatus(rej.Taxid!, "REJECTED");
        var onRej = NewInvoice(ins: 2, irtaxid: rej.Taxid, inno: rej.Inno);
        var rrj = Send(onRej, "اصلاحی روی مرجع ردشده");
        // ص۱۶ بند ۳ شرط وضعیت را فقط وقتی می‌گذارد که مرجع *خودش* اصلاحی یا
        // برگشتی باشد. روی یک اصلیِ ردشده، متن سند منعی ندارد.
        //
        // ⚠ این برداشت از متن سند است و با سامانه واقعی آزموده نشده. اگر روزی
        //   دیدید سامانه چنین اصلاحی‌ای را رد می‌کند، اینجا و در شبیه‌ساز
        //   (moadian_mock.py، بخش صورتحساب ارجاعی) باید سخت‌گیرانه شود.
        Check("۸-۱۰ اصلاحی روی مرجعِ اصلیِ ردشده پذیرفته می‌شود (برداشت از ص۱۶ — آزموده‌نشده)",
              rrj.Ok, rrj.Codes);
    }

    // ================================================================ گروه ۹

    private static void G9_Chain()
    {
        // این سناریو عینا همان چیزی است که در سندباکس واقعی اتفاق افتاد.
        // پنج ارسال واقعی ثبت شده بود و قاعده زیر هر پنج را توضیح می‌دهد:
        //
        //   ص۱۶ بند ۳ : شرط «مرجع باید تایید شده باشد» فقط وقتی اعمال می‌شود
        //               که مرجع *خودش* اصلاحی یا برگشتی باشد.
        //   شرط دوم   : روی هر مرجع فقط یک اصلاحی/برگشتی غیرابطال‌شده مجاز است،
        //               مستقل از نوع مرجع.

        var original = NewInvoice(ins: 1);
        var r0 = Send(original, "اصلی");
        Check("۹-۱ اصلی ثبت شد", r0.Ok, r0.Codes);

        // اصلاحی روی اصلیِ هنوز تاییدنشده — در سندباکس واقعی این *پذیرفته* شد
        var c1 = NewInvoice(ins: 2, irtaxid: original.Taxid, inno: original.Inno);
        var r1 = Send(c1, "اصلاحی ۱ روی اصلیِ در انتظار واکنش");
        Check("۹-۲ اصلاحی روی اصلیِ تاییدنشده پذیرفته می‌شود (مرجع اصلی است، نه اصلاحی)",
              r1.Ok, r1.Codes);

        // اصلاحی موازی روی همان مرجع — شرط دوم
        var c2 = NewInvoice(ins: 2, irtaxid: original.Taxid, inno: original.Inno);
        var r2 = Send(c2, "اصلاحی موازی روی همان مرجع");
        Check("۹-۳ اصلاحی دوم روی همان مرجع رد می‌شود (زنجیره باید خطی باشد)",
              !r2.Ok && r2.Codes.Contains("0300601"), r2.Codes);

        // اصلاحی روی اصلاحیِ تاییدنشده — همان خطای ۲۲:۴۳ و ۲۲:۵۲ سندباکس
        var c3 = NewInvoice(ins: 2, irtaxid: c1.Taxid, inno: c1.Inno);
        var r3 = Send(c3, "اصلاحی پلکانی روی اصلاحیِ تاییدنشده");
        Check("۹-۴ اصلاحی روی اصلاحیِ تاییدنشده رد می‌شود (همان خطای سندباکس)",
              !r3.Ok && r3.Codes.Contains("0300601"), r3.Codes);

        // حالا با تایید همان اصلاحی
        SetStatus(c1.Taxid!, "CONFIRMED");
        var c4 = NewInvoice(ins: 2, irtaxid: c1.Taxid, inno: c1.Inno);
        var r4 = Send(c4, "اصلاحی پلکانی روی اصلاحیِ تاییدشده");
        Check("۹-۵ اصلاحی پلکانی مرتبه دوم پذیرفته می‌شود", r4.Ok, r4.Codes);

        SetStatus(c4.Taxid!, "CONFIRMED");
        var c5 = NewInvoice(ins: 2, irtaxid: c4.Taxid, inno: c4.Inno);
        var r5 = Send(c5, "اصلاحی پلکانی مرتبه سوم");
        Check("۹-۶ زنجیره سه‌مرحله‌ای تا انتها کار می‌کند", r5.Ok, r5.Codes);

        var c6 = NewInvoice(ins: 2, irtaxid: original.Taxid, inno: original.Inno);
        var r6 = Send(c6, "بازگشت به مرجع اول پس از دو پله");
        Check("۹-۷ بازگشت به مرجع اولِ زنجیره رد می‌شود",
              !r6.Ok && r6.Codes.Contains("0300601"), r6.Codes);

        // ص۱۷ بند ۲ : ابطالی نمی‌تواند مرجع باشد
        var baseForVoid = NewInvoice(ins: 1);
        Send(baseForVoid, "اصلی برای ابطال");
        var voided = NewInvoice(ins: 3, irtaxid: baseForVoid.Taxid, inno: baseForVoid.Inno);
        var rv = Send(voided, "ابطالی");
        if (rv.Ok)
        {
            var onVoid = NewInvoice(ins: 2, irtaxid: voided.Taxid, inno: voided.Inno);
            var rov = Send(onVoid, "اصلاحی روی یک ابطالی");
            Check("۹-۸ از صورتحساب ابطالی نمی‌توان به عنوان مرجع استفاده کرد (ص۱۷ بند ۲)",
                  !rov.Ok && rov.Codes.Contains("0300601"), rov.Codes);
        }
        else
        {
            Check("۹-۸ ابطالی برای آزمون مرجع ثبت شد", false, rv.Codes);
        }
    }

    // ================================================================ گروه ۱۰

    private static void G10_ReferenceSerial()
    {
        var baseInv = NewInvoice(ins: 1);
        Send(baseInv, "اصلی");
        SetStatus(baseInv.Taxid!, "CONFIRMED");

        // همان سریال مرجع — رفتار عادی برنامه
        var same = NewInvoice(ins: 2, irtaxid: baseInv.Taxid, inno: baseInv.Inno);
        var rs = Send(same, "اصلاحی با همان سریال مرجع");
        Check("۱۰-۱ اصلاحی با همان سریال مرجع پذیرفته می‌شود (رد نمی‌شود)",
              rs.Ok, rs.Codes);
        Check("۱۰-۲ و هیچ هشداری هم نمی‌گیرد",
              !rs.Codes.Contains("1300501"), rs.Codes);

        // سریال متفاوت — فقط هشدار، نه خطا
        var other = NewInvoice(ins: 1);
        Send(other, "اصلی دوم");
        SetStatus(other.Taxid!, "CONFIRMED");
        var diff = NewInvoice(ins: 2, irtaxid: other.Taxid);   // سریال تصادفی جدید
        var rd = Send(diff, "اصلاحی با سریال متفاوت");
        Check("۱۰-۳ سریال متفاوت با مرجع فقط هشدار 1300501 می‌گیرد",
              rd.Codes.Contains("1300501"), rd.Codes);
        Check("۱۰-۴ و صورتحساب با وجود هشدار پذیرفته می‌شود", rd.Ok, rd.Codes);
    }

    // ================================================================ گروه ۱۱

    private static void G11_Bulk()
    {
        var good1 = NewInvoice(ins: 1);
        var good2 = NewInvoice(ins: 1);
        var bad = NewInvoice(ins: 1);
        bad.Tob = 2; bad.Tinb = "1234567890";          // طول غلط

        var refs = SendPacketBatch(new[] { good1, good2, bad });
        Check("۱۱-۱ هر سه بسته کد رهگیری گرفتند", refs.Count == 3, refs.Count.ToString());

        var r1 = Lookup(refs[0]); var r2 = Lookup(refs[1]); var r3 = Lookup(refs[2]);
        Check("۱۱-۲ بسته اول پذیرفته شد", r1?.ok == true, Join(r1));
        Check("۱۱-۳ بسته دوم پذیرفته شد", r2?.ok == true, Join(r2));
        Check("۱۱-۴ بسته سوم مستقلا رد شد (بقیه را خراب نکرد)",
              r3?.ok == false && r3.Value.codes.Contains("0101204"), Join(r3));
    }

    // ================================================================ گروه ۱۲

    private static void G12_Inquiry()
    {
        var inv = NewInvoice(ins: 1);
        var r = Send(inv, "برای استعلام");
        Check("۱۲-۱ صورتحساب ثبت شد", r.Ok, r.Codes);
        Check("۱۲-۲ وضعیت اولیه در انتظار پردازش است", r.Status == "IN_PROGRESS", r.Status);

        SetStatus(inv.Taxid!, "CONFIRMED");
        var after = Lookup(_lastReference);
        Check("۱۲-۳ پس از تایید، استعلام وضعیت جدید را برمی‌گرداند",
              after?.status == "CONFIRMED", after?.status);

        var missing = Lookup("NOTHING-HERE");
        Check("۱۲-۴ کد رهگیری ناموجود چیزی برنمی‌گرداند", missing == null);
    }

    // ================================================================ گروه ۱۳

    private static void G13_InvoiceType()
    {
        var t1 = NewInvoice(ins: 1);
        var r1 = Send(t1, "نوع اول با شماره اقتصادی");
        Check("۱۳-۱ نوع اول با شناسایی کامل خریدار پذیرفته می‌شود", r1.Ok, r1.Codes);

        var t1bad = NewInvoice(ins: 1);
        t1bad.Tinb = null; t1bad.Bid = null; t1bad.Bpc = null;
        var r1b = Send(t1bad, "نوع اول بدون هیچ شناسه‌ای");
        Check("۱۳-۲ نوع اول بدون شناسه خریدار رد می‌شود",
              !r1b.Ok && r1b.Codes.Contains("0101204"), r1b.Codes);
        Check("۱۳-۳ و MoadianRules هم همان را می‌گیرد",
              !MoadianRules.ValidateBuyer(1, 1, 3, null, null, null, out _));

        var t2 = NewInvoice(ins: 1);
        t2.Inty = 2; t2.Tinb = null; t2.Bid = null; t2.Bpc = null;
        var r2 = Send(t2, "نوع دوم بدون شناسه خریدار");
        Check("۱۳-۴ نوع دوم بدون شناسه خریدار پذیرفته می‌شود", r2.Ok, r2.Codes);
        Check("۱۳-۵ و MoadianRules نوع دوم را معاف می‌داند",
              MoadianRules.ValidateBuyer(2, 1, 3, null, null, null, out _));

        var t3 = NewInvoice(ins: 1);
        t3.Inty = 3; t3.Tinb = null;
        var r3 = Send(t3, "نوع سوم بدون شماره اقتصادی");
        Check("۱۳-۶ نوع سوم بدون شماره اقتصادی پذیرفته می‌شود", r3.Ok, r3.Codes);

        var t9 = NewInvoice(ins: 1); t9.Inty = 9;
        var r9 = Send(t9, "نوع نهم");
        Check("۱۳-۷ نوع صورتحساب نامعتبر با 0300401 رد می‌شود",
              !r9.Ok && r9.Codes.Contains("0300401"), r9.Codes);
        Check("۱۳-۸ CalculateCapInsp هم inty نامعتبر را رد می‌کند",
              CapInsp(1, 1_000_000m, null, 9).err != null);
    }

    // ================================================================ گروه ۱۴

    private static void G14_Settlement()
    {
        var cash = CapInsp(setm: 1, tbill: 1_090_000m, cap: null, inty: 1);
        Check("۱۴-۱ نقدی: cap = کل صورتحساب، insp = صفر",
              cash.err == null && cash.cap == 1_090_000m && cash.insp == 0m,
              $"{cash.cap}/{cash.insp} {cash.err}");

        var credit = CapInsp(setm: 2, tbill: 1_090_000m, cap: null, inty: 1);
        Check("۱۴-۲ نسیه: cap = صفر، insp = کل صورتحساب",
              credit.err == null && credit.cap == 0m && credit.insp == 1_090_000m,
              $"{credit.cap}/{credit.insp} {credit.err}");

        var mixed = CapInsp(setm: 3, tbill: 1_090_000m, cap: 400_000m, inty: 1, tvam: 90_000m);
        Check("۱۴-۳ نقدی/نسیه: cap + insp = کل منهای مالیات و عوارض",
              mixed.err == null && mixed.cap == 400_000m && mixed.insp == 600_000m,
              $"{mixed.cap}/{mixed.insp} {mixed.err}");

        var noCap = CapInsp(setm: 3, tbill: 1_090_000m, cap: null, inty: 1, tvam: 90_000m);
        Check("۱۴-۴ نقدی/نسیه بدون مبلغ نقدی رد می‌شود", noCap.err != null, noCap.err);

        var tooBig = CapInsp(setm: 3, tbill: 1_090_000m, cap: 1_000_000m, inty: 1, tvam: 90_000m);
        Check("۱۴-۵ نقدی/نسیه با مبلغ نقدی برابر مبنا رد می‌شود (نسیه صفر می‌شود)",
              tooBig.err != null, tooBig.err);

        var overBasis = CapInsp(setm: 3, tbill: 1_090_000m, cap: 1_500_000m, inty: 1, tvam: 90_000m);
        Check("۱۴-۶ نقدی/نسیه با مبلغ نقدی بیش از کل رد می‌شود", overBasis.err != null, overBasis.err);

        var zeroBasis = CapInsp(setm: 3, tbill: 90_000m, cap: 10_000m, inty: 1, tvam: 90_000m);
        Check("۱۴-۷ وقتی کل صورتحساب فقط مالیات است، نقدی/نسیه ممکن نیست",
              zeroBasis.err != null, zeroBasis.err);

        var badSetms = new[] { 0, 4, 7, 99 };
        for (int k = 0; k < badSetms.Length; k++)
        {
            var r = CapInsp(setm: badSetms[k], tbill: 1_000_000m, cap: null, inty: 1);
            Check($"۱۴-{Fa(8 + k)} روش تسویه {badSetms[k]} رد می‌شود (فقط ۱ تا ۳ مجاز است)",
                  r.err != null, r.err);
        }

        var sCash = NewInvoice(ins: 1);
        sCash.Setm = 1; sCash.Cap = 1_090_000; sCash.Insp = 0;
        var rCash = Send(sCash, "نقدی");
        Check("۱۴-۱۲ صورتحساب نقدی پذیرفته می‌شود", rCash.Ok, rCash.Codes);

        var sCredit = NewInvoice(ins: 1);
        sCredit.Setm = 2; sCredit.Cap = 0; sCredit.Insp = 1_090_000;
        var rCredit = Send(sCredit, "نسیه");
        Check("۱۴-۱۳ صورتحساب نسیه پذیرفته می‌شود", rCredit.Ok, rCredit.Codes);

        var sMixed = NewInvoice(ins: 1);
        sMixed.Setm = 3; sMixed.Cap = 400_000; sMixed.Insp = 600_000;
        var rMixed = Send(sMixed, "نقدی/نسیه");
        Check("۱۴-۱۴ صورتحساب نقدی/نسیه پذیرفته می‌شود", rMixed.Ok, rMixed.Codes);

        var sCashBad = NewInvoice(ins: 1);
        sCashBad.Setm = 1; sCashBad.Cap = 1_090_000; sCashBad.Insp = 500_000;
        var rCashBad = Send(sCashBad, "نقدی ولی با مبلغ نسیه");
        Check("۱۴-۱۵ نقدی با مبلغ نسیه غیرصفر رد می‌شود",
              !rCashBad.Ok && rCashBad.Codes.Contains("0103003"), rCashBad.Codes);

        var sCreditBad = NewInvoice(ins: 1);
        sCreditBad.Setm = 2; sCreditBad.Cap = 500_000; sCreditBad.Insp = 1_090_000;
        var rCreditBad = Send(sCreditBad, "نسیه ولی با مبلغ نقدی");
        Check("۱۴-۱۶ نسیه با مبلغ نقدی غیرصفر رد می‌شود",
              !rCreditBad.Ok && rCreditBad.Codes.Contains("0102903"), rCreditBad.Codes);

        var sMixedBad = NewInvoice(ins: 1);
        sMixedBad.Setm = 3; sMixedBad.Cap = 400_000; sMixedBad.Insp = 400_000;
        var rMixedBad = Send(sMixedBad, "نقدی/نسیه با مجموع غلط");
        Check("۱۴-۱۷ نقدی/نسیه با مجموع نادرست رد می‌شود",
              !rMixedBad.Ok && rMixedBad.Codes.Contains("0102903"), rMixedBad.Codes);

        var sSetmBad = NewInvoice(ins: 1); sSetmBad.Setm = 5;
        var rSetmBad = Send(sSetmBad, "روش تسویه ۵");
        Check("۱۴-۱۸ روش تسویه نامعتبر با 0102804 رد می‌شود",
              !rSetmBad.Ok && rSetmBad.Codes.Contains("0102804"), rSetmBad.Codes);
    }

    // ================================================================ گروه ۱۵

    private static void G15_Matrix()
    {
        var subjects = new (int ins, string name)[]
        {
            (1, "اصلی"), (2, "اصلاحی"), (3, "ابطالی"), (4, "برگشتی"),
        };
        var settlements = new (int setm, decimal cap, decimal insp, string name)[]
        {
            (1, 1_090_000m, 0m,         "نقدی"),
            (2, 0m,         1_090_000m, "نسیه"),
            (3, 400_000m,   600_000m,   "نقدی/نسیه"),
        };

        int n = 1;
        foreach (var subject in subjects)
        {
            foreach (var st in settlements)
            {
                string? irtaxid = null, inno = null;
                if (subject.ins != 1)
                {
                    var baseInv = NewInvoice(ins: 1);
                    baseInv.Setm = st.setm; baseInv.Cap = st.cap; baseInv.Insp = st.insp;
                    var rb = Send(baseInv, $"مرجع برای {subject.name}/{st.name}");
                    if (!rb.Ok)
                    {
                        Check($"۱۵-{Fa(n++)} {subject.name} با تسویه {st.name}", false, "مرجع ثبت نشد");
                        continue;
                    }
                    SetStatus(baseInv.Taxid!, "CONFIRMED");
                    irtaxid = baseInv.Taxid; inno = baseInv.Inno;
                }

                var inv = NewInvoice(ins: subject.ins, irtaxid: irtaxid, inno: inno);
                inv.Setm = st.setm; inv.Cap = st.cap; inv.Insp = st.insp;
                var r = Send(inv, $"{subject.name} / {st.name}");
                Check($"۱۵-{Fa(n++)} {subject.name} با تسویه {st.name} پذیرفته می‌شود", r.Ok, r.Codes);
            }
        }

        foreach (var st in settlements)
        {
            var inv = NewInvoice(ins: 1);
            inv.Inty = 2; inv.Tinb = null; inv.Bid = null; inv.Bpc = null;
            inv.Setm = st.setm; inv.Cap = st.cap; inv.Insp = st.insp;
            var r = Send(inv, $"نوع دوم / {st.name}");
            Check($"۱۵-{Fa(n++)} صورتحساب نوع دوم با تسویه {st.name} پذیرفته می‌شود", r.Ok, r.Codes);
        }
    }

    /// <summary>فراخوانی CalculateCapInsp که private است، بدون دست زدن به کد اصلی.</summary>
    private static (decimal? cap, decimal? insp, string? err) CapInsp(
        int setm, decimal tbill, decimal? cap, int inty, decimal tvam = 0m, decimal todam = 0m)
    {
        var type = typeof(Prg_Moadian.Bulk.SendInvoiceBulk);
        var m = type.GetMethod("CalculateCapInsp",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)!;
        var instance = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        var result = m.Invoke(instance, new object?[] { setm, tbill, cap, inty, tvam, todam })!;
        var rt = result.GetType();
        return ((decimal?)rt.GetField("Item1")!.GetValue(result),
                (decimal?)rt.GetField("Item2")!.GetValue(result),
                (string?)rt.GetField("Item3")!.GetValue(result));
    }

    // ================================================================ کمکی‌ها


    // ================================================================ گروه ۲۶

    /// <summary>
    /// شبیه‌سازی زنده — ادعاها را از «نظری» به «دیده‌شده» تبدیل می‌کند.
    ///
    /// از همان مسیر واقعیِ رمزنگاری‌شده می‌رود که برنامه در عمل استفاده می‌کند،
    /// نه از یک میان‌بر تستی.
    /// </summary>
    private static void G26_Simulation()
    {
        // ------------------------------------------------ عوارض غیرصفر
        //
        // ص۷۳ جدول ۵۳ ردیف ۱ :  Os = Ks + Is + Ks2 + Ks3
        //   Ks = مالیات، Is = بعد از تخفیف، Ks2 = عوارض، Ks3 = وجوه قانونی
        //
        // فرمول برنامه Tsstam = Adis + Vam است، یعنی Ks2 و Ks3 را ندارد. امروز
        // بی‌اثر است چون هر دو همیشه صفرند. اینجا عمدا صفر نیستند تا معلوم شود
        // اگر روزی پر شوند دقیقا چه می‌شود.

        const decimal Adis = 1_000_000m, Vam = 90_000m, Odam = 50_000m, Olam = 25_000m;

        var h1 = NewInvoice(1);
        h1.Todam = Odam + Olam;
        h1.Tbill = Adis + Vam + Odam + Olam;
        h1.Cap = h1.Tbill;
        var rWrong = Send(h1, "عوارض غیرصفر با فرمول فعلی", b =>
        {
            b.Odam = Odam; b.Olam = Olam;
            b.Tsstam = Adis + Vam;               // فرمول فعلی برنامه
        });
        Check("۲۶-۱ سرور ساختگی: با عوارض غیرصفر فرمول فعلی مبلغ کل قلم را رد می‌کند",
              !rWrong.Ok && rWrong.Codes.Contains("0105305"), rWrong.Codes);

        var h2 = NewInvoice(1);
        h2.Todam = Odam + Olam;
        h2.Tbill = Adis + Vam + Odam + Olam;
        h2.Cap = h2.Tbill;
        var rRight = Send(h2, "عوارض غیرصفر با فرمول سند", b =>
        {
            b.Odam = Odam; b.Olam = Olam;
            b.Tsstam = Adis + Vam + Odam + Olam; // فرمول ص۷۳
        });
        Check("۲۶-۲ سرور ساختگی: همان فاکتور با فرمول ص۷۳ را می‌پذیرد",
              rRight.Ok, rRight.Codes);

        Console.WriteLine("      · واگرایی واقعی است نه نظری: تا وقتی عوارض صفر باشد " +
                          "دو فرمول یک عدد می‌دهند، و به محض غیرصفر شدن سند رد می‌کند.");

        // ------------------------------------------------ نقدی/نسیه (setm=3)
        //
        // ص۴۶ جدول ۲۵ ردیف ۲ :  C  = Xs − W2 − W − Cr
        // ص۴۷ جدول ۲۶ ردیف ۲ :  Cr = Xs − W2 − W − C
        //
        // یعنی مبنای تسویه «مجموع صورتحساب منهای مالیات و عوارض» است.
        // در دیتابیس صفر فاکتور setm=3 هست، پس این تنها جای آزمودنش است.

        // مبنا باید از خودِ سرصفحه بیاید، نه از ثابت‌های بالا — وگرنه اگر روزی
        // پیش‌فرض‌های NewInvoice عوض شود، این تست بی‌آنکه معلوم باشد چرا می‌شکند.
        var h3 = NewInvoice(1);
        decimal tbill = h3.Tbill;
        decimal basis = MoadianRules.SettlementBase(h3.Tbill, h3.Tvam, h3.Todam);
        h3.Setm = 3; h3.Cap = 400_000; h3.Insp = basis - 400_000;
        var rMix = Send(h3, "نقدی/نسیه با فرمول ص۴۶/۴۷");
        Check("۲۶-۳ سرور ساختگی: نقدی/نسیه با فرمول ص۴۶/۴۷ را می‌پذیرد",
              rMix.Ok, $"cap {h3.Cap} + insp {h3.Insp} = {basis} در برابر مجموع {tbill} — {rMix.Codes}");

        var h4 = NewInvoice(1);
        h4.Setm = 3; h4.Cap = 400_000; h4.Insp = h4.Tbill - 400_000;   // مالیات کم نشده
        var rMixBad = Send(h4, "نقدی/نسیه بدون کسر مالیات");
        Check("۲۶-۴ سرور ساختگی: نقدی/نسیه‌ای که مالیات را کم نکرده رد می‌کند",
              !rMixBad.Ok, rMixBad.Codes);

        // ------------------------------------------------ ارسال مجدد
        //
        // همان کاری که دکمهٔ RESEND_BTN می‌کند: عینا همان بسته، همان شماره
        // مالیاتی، همان سریال، همان تاریخ.

        var orig = NewInvoice(1);
        var rFirst = Send(orig, "ارسال اول");
        Check("۲۶-۵ ارسال اول پذیرفته می‌شود", rFirst.Ok, rFirst.Codes);

        var dup = NewInvoice(1, inno: orig.Inno);
        dup.Taxid = orig.Taxid;                 // ← نکتهٔ اصلی: شماره مالیاتی یکسان
        dup.Indatim = orig.Indatim;
        dup.Indati2m = orig.Indati2m;
        var rDup = Send(dup, "ارسال مجدد عینا");
        Check("۲۶-۶ ارسال مجدد با همان شماره مالیاتی «تکراری» می‌گیرد، ثبت دوم نمی‌شود",
              !rDup.Ok && rDup.Codes.Contains("0300101"), rDup.Codes);

        // حالا همان معامله با شماره مالیاتی تازه — تله‌ای که در گروه کاربران
        // گزارش شده: «اگه با شماره مالیاتی جدید بفرستی دوبار ثبت میشه و باید
        // یکی رو ابطال کنی».
        //
        // تنها کلید یکتایی، شماره مالیاتی است؛ نه سامانه و نه سرور ساختگی
        // «همان معامله» را تشخیص نمی‌دهند. پس صرفِ پذیرفته‌شدن چیزی را ثابت
        // نمی‌کند — باید نشان داد *دو* سند پذیرفته‌شده کنار هم باقی می‌مانند.
        var renum = NewInvoice(1);
        renum.Indatim = orig.Indatim;          // همان تاریخ
        renum.Indati2m = orig.Indati2m;
        renum.Tbill = orig.Tbill;              // همان مبالغ
        renum.Tadis = orig.Tadis; renum.Tvam = orig.Tvam;
        renum.Tprdis = orig.Tprdis; renum.Cap = orig.Cap;
        renum.Tinb = orig.Tinb;                // همان خریدار
        var rRenum = Send(renum, "همان معامله با شماره مالیاتی تازه");

        int accepted = CountAccepted(orig.Taxid, renum.Taxid);
        Check("۲۶-۷ همان معامله با شماره مالیاتی تازه، دو سند پذیرفته‌شده باقی می‌گذارد",
              rRenum.Ok && renum.Taxid != orig.Taxid && accepted == 2,
              $"{accepted} سند پذیرفته‌شده برای یک معامله — {rRenum.Codes}");

        Console.WriteLine("      · یعنی شماره مالیاتی یکسان همان چیزی است که ارسال مجدد را بی‌خطر می‌کند؛ " +
                          "تازه‌کردنش دو سند می‌سازد.");
    }

    /// <summary>چند تا از این شماره‌های مالیاتی در سرور ساختگی پذیرفته‌شده نشسته‌اند.</summary>
    private static int CountAccepted(params string[] taxids)
    {
        try
        {
            var json = Control.GetStringAsync(BaseUrl.TrimEnd('/') + "/__state").GetAwaiter().GetResult();
            var node = System.Text.Json.Nodes.JsonNode.Parse(json);
            var invoices = node?["invoices"]?.AsObject();
            if (invoices is null) return -1;
            return taxids.Count(t => invoices.ContainsKey(t));
        }
        catch { return -1; }
    }

    private sealed record SendResult(bool Ok, string Codes, string Status);

    private static string _lastReference = "";

    private static TaxModel.InvoiceModel.Header NewInvoice(
        int ins, string? irtaxid = null, string? inno = null, DateTime? issuedAt = null)
    {
        var when = issuedAt ?? DateTime.Now;
        var fn = new CL_FUNTIONS();

        return new TaxModel.InvoiceModel.Header
        {
            Taxid = _tax.RequestTaxId(MemoryId, when),
            Indatim = TaxService.ConvertDateToLong(when),
            Indati2m = TaxService.ConvertDateToLong(when),
            Inty = 1,
            Inno = inno ?? fn.GenerateFixedLengthInno("1405", Random.Shared.Next(1, 900_000)),
            Irtaxid = irtaxid,
            Inp = 1,
            Ins = ins,
            Tins = "11111111111",
            Tob = 3,
            Tinb = "12345678901",
            Setm = 1,
            Cap = 1_090_000,
            Insp = 0,
            Tbill = 1_090_000,
            Tvam = 90_000,
            Tprdis = 1_000_000,
            Tdis = 0,
            Tadis = 1_000_000,
        };
    }

    private static List<TaxModel.InvoiceModel.Body> NewBody(int count = 1) =>
        Enumerable.Range(0, count).Select(_ => new TaxModel.InvoiceModel.Body
        {
            Sstid = "2820000000000",
            Sstt = "کالای آزمایشی",
            Mu = "1627",
            Am = 10,
            Fee = 100_000,
            Prdis = 1_000_000,
            Dis = 0,
            Adis = 1_000_000,
            Vra = 9,
            Vam = 90_000,
            Tsstam = 1_090_000,
        }).ToList();

    private static SendResult Send(TaxModel.InvoiceModel.Header header, string label,
                                   Action<TaxModel.InvoiceModel.Body>? bodyMutator = null)
        => SendMulti(header, 1, label, bodyMutator);

    private static SendResult SendMulti(TaxModel.InvoiceModel.Header header, int lines, string label,
                                        Action<TaxModel.InvoiceModel.Body>? bodyMutator = null)
    {
        try
        {
            var body = NewBody(lines);
            if (bodyMutator != null) foreach (var b in body) bodyMutator(b);

            var resp = _tax.SendInvoices(header, body, new List<TaxModel.InvoiceModel.Payment>());
            _lastReference = resp.ReferenceNumber;

            var rec = Lookup(resp.ReferenceNumber);
            string codes = rec is null ? "(بدون پاسخ)" : string.Join(",", rec.Value.codes);
            Console.WriteLine($"      · {label}: {(rec?.ok == true ? "پذیرفته" : "رد")} {codes}");
            return new SendResult(rec?.ok == true, codes, rec?.status ?? "");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"      · {label}: استثنا — {ex.Message}");
            return new SendResult(false, "EXCEPTION:" + ex.Message, "");
        }
    }

    /// <summary>چند صورتحساب در یک درخواست — مسیر ارسال گروهی.</summary>
    private static List<string> SendPacketBatch(IEnumerable<TaxModel.InvoiceModel.Header> headers)
    {
        var dtos = headers.Select(h => new InvoiceDto
        {
            Header = new InvoiceHeaderDto
            {
                Taxid = h.Taxid, Indatim = h.Indatim, Indati2m = h.Indati2m,
                Inty = h.Inty, Inno = h.Inno, Irtaxid = h.Irtaxid, Inp = h.Inp, Ins = h.Ins,
                Tins = h.Tins, Tob = h.Tob, Bid = h.Bid, Tinb = h.Tinb, Bpc = h.Bpc, Bbc = h.Bbc,
                Setm = h.Setm, Cap = h.Cap, Tbill = h.Tbill, Tvam = h.Tvam,
                Tprdis = h.Tprdis, Tdis = h.Tdis, Tadis = h.Tadis,
            },
            Body = NewBody().Select(b => new InvoiceBodyDto
            {
                Sstid = b.Sstid, Sstt = b.Sstt, Mu = b.Mu, Am = b.Am, Fee = b.Fee,
                Prdis = b.Prdis, Dis = b.Dis, Adis = b.Adis, Vra = b.Vra, Vam = b.Vam,
                Tsstam = b.Tsstam,
            }).ToList(),
            Payments = new List<PaymentDto>(),
            Extension = new List<InvoiceExtension>(),
        }).ToList();

        // پاسخ‌ها ترتیب ندارند (HashSet)؛ با uid خودمان به فاکتور برمی‌گردانیم.
        var wrapped = dtos.Select(d => new InvoiceDtoWrapper { Invoice = d, Uid = Guid.NewGuid().ToString() }).ToList();
        var resp = TaxApiService.Instance.TaxApis.SendTspInvoices(wrapped, null);
        var byUid = (resp?.Body?.Result ?? new HashSet<PacketResponse>())
            .Where(x => x.Uid != null).ToDictionary(x => x.Uid, x => x.ReferenceNumber);
        return byUid.Count == 0 ? new List<string>()
            : wrapped.Select(w => byUid.TryGetValue(w.Uid, out var r) ? r : null).ToList();
    }

    private static (bool ok, string status, List<string> codes)? Lookup(string reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;
        var json = Control.GetStringAsync(BaseUrl.TrimEnd('/') + "/__state").GetAwaiter().GetResult();
        using var doc = JsonDocument.Parse(json);

        foreach (var bucket in new[] { "invoices", "rejected" })
        {
            if (!doc.RootElement.TryGetProperty(bucket, out var obj)) continue;
            foreach (var p in obj.EnumerateObject())
            {
                if (p.Value.GetProperty("reference").GetString() != reference) continue;
                var codes = new List<string>();
                foreach (var e in p.Value.GetProperty("errors").EnumerateArray())
                    codes.Add(e.GetProperty("code").GetString()!);
                foreach (var w in p.Value.GetProperty("warnings").EnumerateArray())
                    codes.Add(w.GetProperty("code").GetString()!);
                return (p.Value.GetProperty("success").GetBoolean(),
                        p.Value.GetProperty("status").GetString()!,
                        codes);
            }
        }
        return null;
    }

    private static string Fa(int n) =>
        string.Concat(n.ToString().Select(c => (char)('۰' + (c - '0'))));

    private static string Join((bool ok, string status, List<string> codes)? r) =>
        r is null ? "(بدون پاسخ)" : string.Join(",", r.Value.codes);

    private static void SetStatus(string taxid, string status) =>
        Control.PostAsJsonAsync(BaseUrl.TrimEnd('/') + "/__set_status", new { taxid, status })
               .GetAwaiter().GetResult();

    private static void Reset() =>
        Control.PostAsJsonAsync(BaseUrl.TrimEnd('/') + "/__reset", new { })
               .GetAwaiter().GetResult();

    private static bool ServerAlive()
    {
        try
        {
            Control.Timeout = TimeSpan.FromSeconds(3);
            return Control.GetAsync(BaseUrl.TrimEnd('/') + "/__ping")
                          .GetAwaiter().GetResult().IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private static void Banner(string title)
    {
        Console.WriteLine();
        Console.WriteLine(new string('=', 70));
        Console.WriteLine("  " + title);
        Console.WriteLine(new string('=', 70));
    }

    private static void Check(string name, bool ok, string? detail = "")
    {
        if (ok) { _pass++; Console.WriteLine("  [OK]   " + name); }
        else
        {
            _fail++;
            Failures.Add(name + (string.IsNullOrEmpty(detail) ? "" : "  ← " + detail));
            Console.WriteLine("  [FAIL] " + name +
                              (string.IsNullOrEmpty(detail) ? "" : "  ← " + detail));
        }
    }

    private static int Summary()
    {
        Console.WriteLine();
        Console.WriteLine(new string('=', 70));
        Console.WriteLine($"  موفق: {_pass}    ناموفق: {_fail}");
        if (Failures.Count > 0)
        {
            Console.WriteLine();
            foreach (var f in Failures) Console.WriteLine("   ✗ " + f);
        }
        Console.WriteLine(new string('=', 70));
        return _fail == 0 ? 0 : 1;
    }

    // ================================================================ گروه ۳۵

    private static void G35_Article9Simulation()
    {
        var fn = new CL_FUNTIONS();
        var now = DateTime.Now;
        var priorYearIssued = now.AddDays(-200);
        var insideDeadline = now.AddDays(-5);

        // ۱) قواعد opt-in (قفل پیش‌فرض دست‌نخورده و محدودیت ۱۲ روز)
        Check("۳۵-۱ بدون اجازه کاربر (و حتی با AutoArticle9=false)، فاکتور سال قبل هم Insr=null می‌ماند",
              MoadianRules.ResolveInsr(priorYearIssued, now) == null &&
              MoadianRules.ResolveInsr(priorYearIssued, now, allowArticle9: false) == null);
        Check("۳۵-۲ با اجازه صریح کاربر برای فاکتور ۲۰۰ روزه، Insr=1 برمی‌گردد",
              MoadianRules.ResolveInsr(priorYearIssued, now, allowArticle9: true) == 1);
        Check("۳۵-۳ برای فاکتور داخل مهلت (۵ روزه)، حتی با روشن بودن گزینه ماده ۹ مقدار Insr=null است",
              MoadianRules.ResolveInsr(insideDeadline, now, allowArticle9: true) == null);
        var warnMsg = MoadianRules.BuildArticle9WarningMessage(200);
        Check("۳۵-۴ متن هشدار شامل ماده ۹، ماده ۲۲، ارزش افزوده/سقف فروش و ثبت سابقه است",
              warnMsg.Contains("ماده ۹") && warnMsg.Contains("ماده ۲۲") && warnMsg.Contains("سقف فروش"));

        // ۲) شبیه‌سازی ارسال فاکتور سال قبل روی سرور ساختگی (moadian_mock)
        var oldNoFlag = NewInvoice(ins: 1, issuedAt: priorYearIssued);
        oldNoFlag.Inno = fn.GenerateFixedLengthInno("1404", 12345);
        oldNoFlag.Insr = MoadianRules.ResolveInsr(priorYearIssued, now, allowArticle9: false);
        var rOldNoFlag = Send(oldNoFlag, "سال قبل بدون ماده ۹");
        Check("۳۵-۵ فاکتور ۲۰۰ روزه سال قبل بدون Insr=1 با 0200201 رد می‌شود",
              !rOldNoFlag.Ok && rOldNoFlag.Codes.Contains("0200201"), rOldNoFlag.Codes);

        var oldStaleIndati2m = NewInvoice(ins: 1, issuedAt: priorYearIssued);
        oldStaleIndati2m.Tins = "11111111119";
        oldStaleIndati2m.Inno = fn.GenerateFixedLengthInno("1404", 12346);
        oldStaleIndati2m.Insr = MoadianRules.ResolveInsr(priorYearIssued, now, allowArticle9: true);
        oldStaleIndati2m.Indati2m = oldStaleIndati2m.Indatim; // خطای ص۲۸ ردیف ۷
        var rStale = Send(oldStaleIndati2m, "ماده ۹ با indati2m قدیمی");
        var vStale = InvoiceValidator.Validate(oldStaleIndati2m, new List<Prg_Moadian.CNNMANAGER.TaxModel.InvoiceModel.Body>
        {
            new() { Sstid = "2720000114541", Sstt = "تست", Mu = "1627", Am = 1, Fee = 1_000_000, Prdis = 1_000_000, Dis = 0, Adis = 1_000_000, Vra = 9, Vam = 90_000, Tsstam = 1_090_000 }
        });
        Check("۳۵-۶ ماده ۹ با Indati2m قدیمی هم در اعتبارسنجی محلی خطا می‌گیرد هم در سرور رد می‌شود",
              !rStale.Ok && rStale.Codes.Contains("0200201") && !vStale.IsValid && vStale.Errors.Any(e => e.Contains("تاریخ ثبت")),
              rStale.Codes + " | " + string.Join(";", vStale.Errors));

        var oldValid = NewInvoice(ins: 1, issuedAt: priorYearIssued);
        oldValid.Tins = "11111111119";
        oldValid.Inno = fn.GenerateFixedLengthInno("1404", 12347);
        oldValid.Insr = MoadianRules.ResolveInsr(priorYearIssued, now, allowArticle9: true);
        oldValid.Indati2m = TaxService.ConvertDateToLong(now);
        var rOldValid = Send(oldValid, "سال قبل ماده ۹ کامل");
        var vValid = InvoiceValidator.Validate(oldValid, new List<Prg_Moadian.CNNMANAGER.TaxModel.InvoiceModel.Body>
        {
            new() { Sstid = "2720000114541", Sstt = "تست", Mu = "1627", Am = 1, Fee = 1_000_000, Prdis = 1_000_000, Dis = 0, Adis = 1_000_000, Vra = 9, Vam = 90_000, Tsstam = 1_090_000 }
        });
        Check("۳۵-۷ فاکتور ۲۰۰ روزه سال قبل (Inno=1404012347 و Insr=1 و Indati2m=جاری) هم محلی معتبر است هم در سرور پذیرفته می‌شود",
              rOldValid.Ok && oldValid.Inno.StartsWith("1404") && vValid.IsValid && vValid.Warnings.Any(w => w.Contains("ماده ۹")),
              rOldValid.Codes + " | " + string.Join(";", vValid.Errors));

        // ۳) ارجاعیِ ماده ۹ با تاریخ سفارشی قدیمی (شبیه‌سازی منطق WIN_MODIFYINVOICE و CorrectionRunner.BuildPayload)
        var refIssued = priorYearIssued.AddDays(5);
        long refIndatimMs = TaxService.ConvertDateToLong(refIssued);
        long nowMs = TaxService.ConvertDateToLong(now);
        int? refInsr = MoadianRules.ResolveInsr(refIssued, now, allowArticle9: true);
        long refIndatim2Ms = (refInsr == 1) ? nowMs : refIndatimMs;
        var corrTaxid = _tax.RequestTaxId(MemoryId, refIssued);
        var rows = new List<Prg_Moadian.SQLMODELS.TAXDTL>
        {
            new()
            {
                Inty = 1, Inno = fn.GenerateFixedLengthInno("1404", 12348), Irtaxid = oldValid.Taxid,
                Inp = 1, Ins = 2, Insr = refInsr, Tins = "11111111111", Tob = 2, Tinb = "12345678901",
                Ft = 0, Setm = 1, Cap = 1_090_000m, Insp = 0m,
                Tprdis = 1_000_000m, Tdis = 0m, Tadis = 1_000_000m, Tvam = 90_000m, Todam = 0m, Tbill = 1_090_000m,
                Sstid = "2720000114541", Sstt = "کالای اصلاحی", Mu = "1627",
                Am = 1m, Fee = 1_000_000m, Cfee = 0m, Exr = 0m, Prdis = 1_000_000m, Dis = 0m, Adis = 1_000_000m,
                Vra = 9m, Vam = 90_000m, Odt = "0", Odr = 0m, Odam = 0m, Olt = "0", Olr = 0m, Olam = 0m,
                Consfee = 0m, Spro = 0m, Bros = 0m, Tcpbs = 0m, Cop = 0m, Vop = 0m, Tsstam = 1_090_000m,
                Nw = 0m, Ssrv = 0m, Sscv = 0m
            }
        };
        var (corrHeader, corrBodies) = Prg_Moadian.Headless.CorrectionRunner.BuildPayload(
            rows, corrTaxid, refIndatimMs, refIndatim2Ms, refInsr, isEbtali: false);
        var corrRes = _tax.SendInvoices(corrHeader, corrBodies, new List<Prg_Moadian.CNNMANAGER.TaxModel.InvoiceModel.Payment>());
        var corrSt = Lookup(corrRes.ReferenceNumber);
        Check("۳۵-۸ اصلاحیِ ماده ۹ از CorrectionRunner.BuildPayload با Insr=1 و Indati2m جاری در سرور پذیرفته می‌شود",
              corrHeader.Insr == 1 && corrHeader.Indati2m == nowMs && corrSt?.ok == true, Join(corrSt));

        // ۴) ارسال مجدد و مدل دیتابیس (Insr حفظ می‌شود، سفیر تکی گزینه ندارد، سفیر گروهی دارد)
        var fullRow = new Prg_Moadian.SQLMODELS.FULL_TAXDTL
        {
            Taxid = oldValid.Taxid, Indatim_Sec = oldValid.Indatim, Indati2m_Sec = oldValid.Indati2m,
            Inty = 1, Inno = oldValid.Inno, Inp = 1, Ins = 1, Insr = 1,
            Tins = oldValid.Tins, Tob = 2, Tinb = oldValid.Tinb,
            Tprdis = 1_000_000m, Tdis = 0m, Tadis = 1_000_000m, Tvam = 90_000m, Todam = 0m, Tbill = 1_090_000m,
            Setm = 1, Cap = 1_090_000m, Insp = 0m
        };
        var resendHdr = Prg_Moadian.Headless.ResendRunner.CreateHeaderFromFullTaxDtl(fullRow);
        bool bulkHasOpt = typeof(Prg_Moadian.Headless.BulkSendRunner.Request).GetProperty("AllowArticle9") != null;
        bool singleHasOpt = typeof(Prg_Moadian.Headless.SingleSendRunner.Request).GetProperty("AllowArticle9") != null;
        Check("۳۵-۹ ارسال مجدد مقدار Insr=1 را نگه می‌دارد؛ سفیر گروهی گزینه ماده ۹ دارد و سفیر تکی ندارد",
              resendHdr.Insr == 1 && bulkHasOpt && !singleHasOpt,
              $"resendInsr={resendHdr.Insr} bulk={bulkHasOpt} single={singleHasOpt}");

        // ۵) تطابق سورس (ارسال مجدد + درج Insr در همه مسیرها)
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))) dir = dir.Parent;
        var root = dir?.FullName ?? throw new DirectoryNotFoundException("ریشه مخزن پیدا نشد");
        string bulkSrc = File.ReadAllText(Path.Combine(root, "Prg_Moadian", "Bulk", "SendInvoiceBulk.cs"));
        string singleSrc = File.ReadAllText(Path.Combine(root, "Prg_Moadian", "FUNCTIONS", "CL_MOADIAN.cs"));
        string modSrc = File.ReadAllText(Path.Combine(root, "Prg_TrackSentInvoice", "WIN_MODIFYINVOICE.xaml.cs"));
        string corrSrc = File.ReadAllText(Path.Combine(root, "Prg_Moadian", "Headless", "CorrectionRunner.cs"));
        string resendSrc = File.ReadAllText(Path.Combine(root, "Prg_Moadian", "Headless", "ResendRunner.cs"));
        string trackSrc = File.ReadAllText(Path.Combine(root, "Prg_TrackSentInvoice", "MainWindow.xaml.cs"));
        Check("۳۵-۱۰ ستون Insr در دستور INSERT همه مسیرها وجود دارد",
              bulkSrc.Contains("@Insr") && singleSrc.Contains("@Insr") && modSrc.Contains("@Insr") && corrSrc.Contains("@Insr"));

        Check("۳۵-۱۱ کلید دیتابیس در WarningLog دو سال مالی را جدا تشخیص می‌دهد (جدول در دیتابیس سال قبل هم ساخته می‌شود)",
              WarningLog.DatabaseKey("Server=S1;Initial Catalog=Co1405;Integrated Security=True;") !=
              WarningLog.DatabaseKey("Server=S1;Initial Catalog=Co1404;Integrated Security=True;"));

        var oldRegMs = TaxService.ConvertDateToLong(now.AddDays(-20));
        var freshRegMs = TaxService.ConvertDateToLong(now);
        Check("۳۵-۱۲ تشخیص انقضای تاریخ ثبت در ارسال مجدد ماده ۹ درست کار می‌کند",
              Prg_Moadian.Headless.ResendRunner.IsArticle9RegistrationExpired(1, oldRegMs, now) &&
              !Prg_Moadian.Headless.ResendRunner.IsArticle9RegistrationExpired(1, freshRegMs, now) &&
              !Prg_Moadian.Headless.ResendRunner.IsArticle9RegistrationExpired(null, oldRegMs, now));

        bool hasThreeChoices = Enum.GetValues<CL_MOADIAN.Article9Decision>().Length == 3;
        bool ensuresInsrEverywhere =
            corrSrc.Contains("EnsureTaxDtlInsrColumn") &&
            resendSrc.Contains("EnsureTaxDtlInsrColumn") &&
            modSrc.Contains("EnsureTaxDtlInsrColumn") &&
            trackSrc.Contains("EnsureTaxDtlInsrColumn") &&
            singleSrc.Contains("EnsureTaxDtlInsrColumn") &&
            bulkSrc.Contains("EnsureTaxDtlInsrColumn");
        Check("۳۵-۱۳ ارسال تکی هر سه تصمیم مستقل را دارد و همه مسیرها پیش از ارسال وجود ستون Insr را تضمین می‌کنند",
              hasThreeChoices && ensuresInsrEverywhere,
              $"choices={hasThreeChoices} ensure={ensuresInsrEverywhere}");

        var gridRows = new[]
        {
            new Prg_Moadian.SQLMODELS.TRACK_TAXDTL { NUMBER = 9565, Insr = 1, TheStatus = "SUCCESS" },
            new Prg_Moadian.SQLMODELS.TRACK_TAXDTL { NUMBER = 9571, Insr = null, TheStatus = "SUCCESS" },
            new Prg_Moadian.SQLMODELS.TRACK_TAXDTL { NUMBER = 11284, Insr = null, TheStatus = "FAILED" },
        };
        var onlyArt9 = TrackingQueries.FilterRows(gridRows, "", true).ToList();
        var art9PlusOtherSearch = TrackingQueries.FilterRows(gridRows, "9571", true).ToList();
        var searchWordArt9 = TrackingQueries.FilterRows(gridRows, "ماده ۹", false).ToList();
        var searchDigitNine = TrackingQueries.FilterRows(gridRows, "9", false).ToList();
        Check("۳۵-۱۴ فیلتر و شمارش ماده ۹ در پنجره پیگیری ترکیب‌های متنی و تیک را درست می‌فیلتر می‌کند",
              TrackingQueries.GridSql(0, true).Contains("Insr") &&
              TrackingQueries.CountArticle9(gridRows) == 1 &&
              TrackingQueries.CountArticle9(null) == 0 &&
              gridRows[0].Article9Label == "ماده ۹" &&
              gridRows[1].Article9Label == "عادی" &&
              onlyArt9.Count == 1 && onlyArt9[0].NUMBER == 9565 &&
              art9PlusOtherSearch.Count == 0 &&
              searchWordArt9.Count == 1 && searchWordArt9[0].NUMBER == 9565 &&
              searchDigitNine.Count == 2 &&
              TrackingQueries.FilterRows(null, "9565", true).Count() == 0,
              $"onlyArt9={onlyArt9.Count} comb={art9PlusOtherSearch.Count} word={searchWordArt9.Count} digit9={searchDigitNine.Count}");
    }
}
