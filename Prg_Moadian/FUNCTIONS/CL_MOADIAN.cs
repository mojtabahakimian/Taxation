using Prg_Moadian.CNNMANAGER;
using Prg_Moadian.SQLMODELS;
using Prg_Moadian.Generaly;
using static Prg_Moadian.Generaly.CL_Generaly;
using System.Text.Json;
using static Prg_Moadian.CNNMANAGER.TaxModel;
using Prg_Moadian.Service;
using TaxCollectData.Library.Business;
using TaxCollectData.Library.Dto.Content;
using TaxCollectData.Library.Dto.Transfer;
using TaxCollectData.Library.Dto;
using Microsoft.Data.SqlClient;
using System.Data;

namespace Prg_Moadian.FUNCTIONS
{
    public static class CL_MOADIAN
    {
        public static CL_CCNNMANAGER dbms = new CL_CCNNMANAGER();
        public static CL_FUNTIONS TheFunctions = new CL_FUNTIONS();

        public static List<DRV_TBL> L_DRV_TBL_US { get; set; } = new List<DRV_TBL>();
        public static List<SAZMAN> L_Baseknow_US { get; set; } = new List<SAZMAN>();

        public static List<TAXDTL> L_TAXDTL_US { get; set; }

        public static Int64 NUMBER { get; set; } = 44;
        public static int TAG { get; set; } = 2;

        static string PrivateKey_Path_US { get; set; } //= @"C:\prg\Taxation\NewInfo\PrivateKey.txt";
        public static string MemoryID { get; set; } // = "A114K8";

        public static string TaxURL { get; set; } = "https://sandboxrc.tax.gov.ir/req/api/";

        /// <summary>
        /// ارسال آزمایشی ارجاعی سفیر: موضوع (ins) و مرجع (irtaxid) فقط برای همین اجرا، روی سربرگ خوانده‌شده در حافظه؛ در
        /// HEAD_LST_EXTENDED نوشته نمی‌شوند تا موضوع و مرجع سامانه‌ی اصلی دست نخورند (ارسال گروهی بعدی ins = 4 را برگشتی حساب
        /// می‌کرد و مقدار کم‌شده را با Ins = 1 به سامانه‌ی اصلی می‌فرستاد). null = همان سربرگ.
        /// </summary>
        public static int? OverrideIns { get; set; }
        public static string? OverrideIrtaxid { get; set; }
        //اصلی//"https://tp.tax.gov.ir/req/api/"

        public static Func<string, bool>? OnValidationWarning { get; set; }

        public enum Article9Decision
        {
            Cancel = 0,
            SendAsArticle9 = 1,
            SendNormalWithoutArticle9 = 2
        }

        /// <summary>تأیید صریح کاربر برای ارسال موضوع ماده ۹ (فقط رابط کاربری دسکتاپ تنظیم می‌کند).</summary>
        public static Func<string, Article9Decision>? OnArticle9Confirm { get; set; }

        /// <summary>مجوز صریح ارسال ماده ۹ بدون پرسش (برای تست یا فراخوانی دارای تأیید قبلی).</summary>
        public static bool AllowArticle9 { get; set; }

        /// <summary>وقتی میزبان با اجرای دومرحله‌ای پاسخ لغو را به شکل توقف برای پرسش می‌گیرد، جواب لغو را ثبت نکن.</summary>
        internal static bool DeferWarningLogOnCancel { get; set; }

        /// <summary>منبع ردیف‌های MOADIAN_WARNLOG؛ SingleSendRunner (سفیر) عوضش می‌کند.</summary>
        public static string LogSource { get; set; } = WarningLog.SourceSingle;

        /// <summary>
        /// پرسیدن «ادامه می‌دهید؟» از میزبان، و ثبت جواب در MOADIAN_WARNLOG. همهٔ پرسش‌های این کلاس از
        /// اینجا می‌گذرند؛ صدا زدن مستقیم OnValidationWarning جواب را بی‌سابقه می‌گذارد.
        /// </summary>
        private static bool AskUser(string question)
        {
            bool ok = OnValidationWarning!(question);
            if (ok || !DeferWarningLogOnCancel)
                WarningLog.Write(LogSource, NUMBER, TAG, null, question, ok ? WarningLog.Continued : WarningLog.Cancelled, WarningLog.IsMain(TaxURL));
            return ok;
        }

        public static int IDD_OF_TAXDTL { get; set; } = -1;

        public static string CALLER_NAME { get; set; }

        /// <summary>
        /// شماره فاکتور دخالی یا شماره سریال داخلی صورت حساب مالیاتی که inno هست و باید ادامه سال قبل هم باشه
        /// </summary>
        public static string StarterInnoNumber { get; set; } = "1";

        public class ErrorResult_PROP
        {
            public int? ConfirmationReferenceId { get; set; }
            public List<Error_PROP> Error { get; set; }
            public List<object> Warning { get; set; }
            public bool Success { get; set; }
        }
        public class Error_PROP
        {
            public string Code { get; set; }
            public string Message { get; set; }
            public string ErrorType { get; set; }
        }

        // توابع کمکی برای جلوگیری از مقادیر نامعتبر
        public static string? SafeString(string? value, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            value = value.Trim();
            return value.Length > maxLength ? value.Substring(0, maxLength) : value;
        }
        public static decimal? SafeDecimal(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return decimal.TryParse(value, out var d) ? d : (decimal?)null;
        }

        /// <summary>
        /// MAIN
        /// </summary>
        /// <param name="args"></param>
        private static void RecordFailedInvoiceLocal(double number, double tag, string errorMessage)
        {
            try
            {
                var idd = TheFunctions.GetNewIDD();
                var yea = dbms.DoGetDataSQL<int>("SELECT TOP 1 YEA FROM dbo.SAZMAN").FirstOrDefault();
                var inno = TheFunctions.GenerateFixedLengthInno(yea.ToString(), (long)number);
                byte apiType = (byte)(TaxURL == "https://tp.tax.gov.ir/req/api/" ? 1 : 0);

                // LOCAL_ERROR : اصلاً به سامانه نرفته (اعتبارسنجی محلی یا انصراف کاربر).
                // با FAILED واقعیِ سامانه یکی نیست و نباید در گزارش‌ها با آن قاطی شود.
                string sql = @"
                    INSERT INTO dbo.TAXDTL
                    (Inno, NUMBER, TAG, TheStatus, TheError, IDD, CRT, ApiTypeSent, Tinb)
                    VALUES
                    (@Inno, @Number, @Tag, 'LOCAL_ERROR', @Error, @IDD, GETDATE(), @Api, @Tinb)";
                // No invoice was sent. Empty buyer data is stored locally, as in
                // SaveTaxDtl; no buyer identity is invented for a validation error.
                dbms.DoExecuteSQL(sql, new { Inno = inno, Number = number, Tag = tag, Error = errorMessage, IDD = idd, Api = apiType, Tinb = string.Empty });
            }
            catch (Exception ex)
            {
                CL_Generaly.DoGetwriteAppenLog($"Failed to record failed invoice: {ex.Message}");
            }
        }

        /// <summary>
        /// حالت استاتیک این کلاس را پاک می‌کند.
        ///
        /// L_DRV_TBL_US و L_Baseknow_US استاتیک‌اند و با AddRange پر می‌شوند، نه
        /// با انتساب. در برنامه واقعی هر ارسال یک پروسه جداست و مشکلی پیش نمی‌آید،
        /// ولی اگر DoSendInvoice دو بار در یک پروسه صدا زده شود (مثلا از یک
        /// هارنس تست یا اگر روزی این کد داخل خود برنامه فراخوانی شود)، ردیف‌های
        /// فاکتور دوم روی اولی اضافه می‌شوند و همه جمع‌ها دو برابر می‌روند.
        /// </summary>
        internal static void ResetState()
        {
            L_TAXDTL_US = new List<TAXDTL>();
            L_DRV_TBL_US.Clear();
            L_Baseknow_US.Clear();
            OverrideIns = null;
            OverrideIrtaxid = null;
        }

        public static void DoSendInvoice(string[] args)
        {
            ResetState();

            var _newsaz = dbms.DoGetDataSQL<SAZMAN>("SELECT MOADINA_SCNUM , YEA , MEMORYID,MEMORYIDsand,PRIVIATEKEY,Dcertificate FROM dbo.SAZMAN").FirstOrDefault();
            // چند حافظه مالیاتی: اگر بخش فاکتور به حافظه دیگری وصل است، حافظه و کلید و گواهی همان (MoadianMemories)
            if (args.Length > 0 && args[0]?.Split('_') is { Length: 3 } memArgs
                && long.TryParse(memArgs[0], out var memNumber) && int.TryParse(memArgs[1], out var memTag))
                MoadianMemories.Apply(_newsaz, MoadianMemories.ForInvoice(dbms, memNumber, memTag));

            TaxService? taxService = default;
            string? privateKey = null;

            try
            {
            if (true) //easey way for debug to avoid api request temporary
            {
                PrivateKey_Path_US = _newsaz.PRIVIATEKEY.Replace("-----BEGIN PRIVATE KEY-----\r\n", "").Replace("\r\n-----END PRIVATE KEY-----\r\n", "").Trim();
                privateKey = PrivateKey_Path_US;
                if (CL_MOADIAN.TaxURL == "https://tp.tax.gov.ir/req/api/")
                {
                    MemoryID = _newsaz.MEMORYID.Trim(); //حافظه مالیاتی اصلی
                }
                else
                {
                    MemoryID = _newsaz.MEMORYIDsand.Trim(); //حافظه مالیاتی تستی سندباکس
                }


                #region Prepair_Get_Input_Text_Passed_And
                if (args.Length > 0)
                {
                    // Access the first command-line argument (index 0)
                    string? input = args[0];
                    if (!(input is null))
                    {

                        if (!string.IsNullOrEmpty(input) && input.Length != 0)
                        {
                            string[]? NUMBER_AND_TAG = input.Split('_');
                            // Check if the input was split into two parts
                            if (NUMBER_AND_TAG.Length == 3)
                            {
                                NUMBER = Int64.Parse(NUMBER_AND_TAG[0]);
                                TAG = Int32.Parse(NUMBER_AND_TAG[1]);
                                CALLER_NAME = NUMBER_AND_TAG[2].ToLower(); //نرم افزاری که اون رو صدا زده
                            }
                        }
                    }
                }
                else
                {
                    Console.WriteLine("No input provided."); return;
                }
                #endregion


                //////MOADINA_SCNUM این حذف شد چون کاریش نداریم

                if (_newsaz != null && _newsaz.YEA > 0)
                {
                    ////StarterInnoNumber = _newsaz.YEA.ToString() + "00" + NUMBER;
                    StarterInnoNumber = TheFunctions.GenerateFixedLengthInno(_newsaz.YEA.ToString(), NUMBER);
                }

                ////TheFunctions.SendSampleInvoiceTest1(MemoryID, privateKey, TaxURL);////return; //Just Test and Get Back--------------------------------------------------------------------------|

                #region TTTTEEEESSSSTTTT
                //TaxApiService.Instance.Init(MemoryID, new SignatoryConfig(privateKey, null), new NormalProperties(ClientType.SELF_TSP), TaxURL);
                //ServerInformationModel serverInformationModel = TaxApiService.Instance.TaxApis.GetServerInformation();
                //TokenModel tokenModel = TaxApiService.Instance.TaxApis.RequestToken();


                //var economicCodeInformation8 = TaxApiService.Instance.TaxApis.GetEconomicCodeInformation("10840014242"); // یزد سپار
                //var economicCodeInformation9 = TaxApiService.Instance.TaxApis.GetEconomicCodeInformation("411375646679");
                //var economicCodeInformation10 = TaxApiService.Instance.TaxApis.GetEconomicCodeInformation("10840011810");
                //var fiscalInformation = TaxApiService.Instance.TaxApis.GetFiscalInformation(MemoryID);
                #endregion

                //Let's Go
                bool useV2 = MoadianV2Transport.ReadUseV2(dbms);
                try
                {
                    taxService = new TaxService(MemoryID, privateKey, TaxURL, useV2, _newsaz.Dcertificate);
                    //CL_Generaly.DoGetwriteAppenLog("TaxService Passed");
                }
                catch (Exception) when (!useV2)
                {
                    CL_ERRLST.ERROR_MAIN_LST.FirstOrDefault(e => e.ER_ID == 1).ER_HAPPENED = true;
                    //CL_Generaly.DoGetwriteAppenLog("ER_ID == 1");
                    return;
                }
                try
                {
                    RequestTokenModel? model = taxService.RequestToken();
                    //CL_Generaly.DoGetwriteAppenLog("taxService.RequestToken Passed");
                }
                catch (Exception er)
                {
                    if (CL_MOADIAN.TaxURL is "https://tp.tax.gov.ir/req/api/") //اصلی
                    {
                        throw new NullyExceptiony("Authentication is not completed or incorrect entered");
                    }
                    else if (CL_MOADIAN.TaxURL is "https://sandboxrc.tax.gov.ir/req/api/") //آزمایشی
                    {
                        if (er.Message is "امضای بسته صحیح نمی باشد")
                        {
                            try
                            {
                                DoGetwriteAppenLog($"From SendingInvoice :{er.Message}  : \n" +
                                $"TaxURL : {CL_MOADIAN.TaxURL} \n" +
                                $"MemoryTax : {CL_MOADIAN.MemoryID}\n" +
                                $"{er.InnerException}");
                            }
                            catch (Exception) { }
                            //throw new NullyExceptiony("Memory Tax is not Match");
                        }
                        throw new NullyExceptiony("Memory Tax is Incorrect");
                    }
                    //CL_Generaly.DoGetwriteAppenLog("ER_ID == 1");
                    return;
                }
            }


            //آماده سازی داده ها {
            L_Baseknow_US.AddRange(dbms.DoGetDataSQL<SAZMAN>("SELECT * FROM dbo.SAZMAN"));


            if (CALLER_NAME == MrCorrect) //اگر مسترکارکت هست
            {
                L_DRV_TBL_US.AddRange(dbms.DoGetDataSQL<DRV_TBL>($@"SELECT DATE_N, NUMBER1, HESAB, ADDRESS, TEL, CODE, ECODE, MCODEM, PCODE, IYALAT, CITY, KALA, MEGH, MABL, MABL_K, VNAMES, N_MOIN, mabkbt, IMBAA, mabkn, BARCODE, MEGHk, MOLAH, DEPART, DEPNAME, NUMBER,tob,DRVD_TBL.sstid,DRVD_TBL.mu,DRVD_TBL.vra, MEGH_MAR, N_KOL, JAY
                  FROM(SELECT dbo.HEAD_BACK_ANBAR.NUMBER1, dbo.HEAD_BACK_ANBAR.NUMBER, dbo.HEAD_BACK_ANBAR.DATE_N, dbo.INVO_LST.NUMBER AS INUMBER, dbo.HEAD_BACK_ANBAR.HTAG, dbo.INVO_LST.ANBAR, dbo.INVO_LST.RADIF, dbo.INVO_LST.CODE, dbo.INVO_LST.MEGH, dbo.INVO_LST.MEGHk, dbo.INVO_LST.MEGH_MAR, dbo.INVO_LST.MANDAH, dbo.INVO_LST.MABL, dbo.INVO_LST.MABL_K, dbo.INVO_LST.FROM_A, dbo.INVO_LST.N_RASID, dbo.INVO_LST.MEGH_R, dbo.INVO_LST.RADAH, dbo.INVO_LST.SANAD_NO, dbo.INVO_LST.ANBARF, dbo.INVO_LST.VAHED_K, dbo.STUF_DEF.NAME, dbo.TCOD_ANBAR.NAMES, dbo.TCOD_VAHEDS.NAMES AS VNAMES, dbo.HEAD_BACK_ANBAR.TAH, dbo.HEAD_BACK_ANBAR.MOLAH, dbo.CUSTKIND.CUSTKNAME, dbo.DEPART.DEPNAME, dbo.SHIFT.SHNAME, dbo.CUST_HESAB.NAME AS HESAB, dbo.CUST_HESAB.ADDRESS, dbo.CUST_HESAB.TEL, ISNULL(dbo.STUF_DEF.NAME, N' ')+N' '+ISNULL(dbo.INVO_LST.MANDAH, N' ') AS KALA, dbo.HEAD_BACK_ANBAR.CUST_NO, dbo.INVO_LST.N_KOL, dbo.INVO_LST.N_MOIN, dbo.HEAD_BACK_ANBAR.FNUMCO, dbo.CUST_HESAB.ECODE, dbo.CUST_HESAB.PCODE, dbo.CUST_HESAB.IYALAT, dbo.CUST_HESAB.MCODEM, dbo.CUST_HESAB.CITY, dbo.INVO_LST.MABL_K-dbo.INVO_LST.N_MOIN AS mabkbt, dbo.INVO_LST.IMBAA, dbo.INVO_LST.MABL_K-dbo.INVO_LST.N_MOIN+dbo.INVO_LST.IMBAA AS mabkn, dbo.CUST_HESAB.CODE_E, dbo.HEAD_BACK_ANBAR.TAKHFIF, dbo.HEAD_BACK_ANBAR.MBAA, dbo.STUF_DEF.N_FANI, dbo.HEAD_BACK_ANBAR.SADER, dbo.HEAD_BACK_ANBAR.ANBARF AS ANBARFF, dbo.OTHER_DTL.REQUEST_NO, dbo.OTHER_DTL.BARNAMEH, dbo.OTHER_DTL.DRIVER, dbo.OTHER_DTL.DRIVER_MOB, dbo.OTHER_DTL.CAMIUN_NUM, dbo.OTHER_DTL.MAGHSAD, dbo.OTHER_DTL.CAM_KHALY, dbo.OTHER_DTL.CAM_POOR, dbo.OTHER_DTL.TOZIH, dbo.OTHER_DTL.CAMIUN, dbo.OTHER_DTL_SUB.CODE AS CODEG, dbo.OTHER_DTL_SUB.CAM_KHALY AS CAM_KHALYG, dbo.OTHER_DTL_SUB.CAM_POOR AS CAM_POORG, dbo.OTHER_DTL_SUB.MEGHk AS MEGHkG, dbo.OTHER_DTL_SUB.TOZIH AS TOZIHG, dbo.OTHER_DTL_SUB.VAZNH, STUF_DEF_1.NAME AS NAMEG, dbo.HEAD_BACK_ANBAR.SHARAYET, dbo.DEPART.DEPART, dbo.INVO_LST.TKHN, dbo.INVO_LST.JAY, dbo.HEAD_BACK_ANBAR.MAS, dbo.HEAD_BACK_ANBAR.HTAG AS TAG, dbo.SALA_DTL.EMZA AS EMZA1, SALA_DTL_1.EMZA AS EMZA2, SALA_DTL_2.EMZA AS EMZA3, dbo.HEAD_BACK_ANBAR.SGN1usid, dbo.HEAD_BACK_ANBAR.sgn2usid, dbo.HEAD_BACK_ANBAR.sgn3usid, dbo.HEAD_LST.SGN1, dbo.HEAD_LST.SGN2, dbo.HEAD_LST.SGN3, dbo.HEAD_LST.SGN4, dbo.STUF_DEF.BARCODE, dbo.CUST_HESAB.tob , dbo.STUF_DEF.sstid,dbo.STUF_DEF.mu , dbo.STUF_DEF.vra
                        FROM dbo.STUF_DEF
                            RIGHT OUTER JOIN dbo.SHIFT
                                             RIGHT OUTER JOIN dbo.DEPART
                                                              RIGHT OUTER JOIN dbo.HEAD_LST
                                                                               INNER JOIN dbo.INVO_LST
                                                                                          INNER JOIN dbo.TCOD_ANBAR ON dbo.INVO_LST.ANBAR=dbo.TCOD_ANBAR.CODE
                                                                                          INNER JOIN dbo.HEAD_BACK_ANBAR ON dbo.INVO_LST.NUMBER=dbo.HEAD_BACK_ANBAR.NUMBER AND dbo.INVO_LST.TAG=dbo.HEAD_BACK_ANBAR.HTAG ON dbo.HEAD_LST.NUMBER=dbo.HEAD_BACK_ANBAR.NUMBER AND dbo.HEAD_LST.TAG=dbo.HEAD_BACK_ANBAR.TAG ON dbo.DEPART.DEPATMAN=dbo.HEAD_BACK_ANBAR.DEPATMAN
                                                              LEFT OUTER JOIN dbo.CUSTKIND ON dbo.HEAD_BACK_ANBAR.CUST_KIND=dbo.CUSTKIND.CUST_COD ON dbo.SHIFT.SHIFT_ID=dbo.HEAD_BACK_ANBAR.SHIFT
                                             LEFT OUTER JOIN dbo.OTHER_DTL ON dbo.HEAD_BACK_ANBAR.NUMBER=dbo.OTHER_DTL.NUMBER AND dbo.HEAD_BACK_ANBAR.HTAG=dbo.OTHER_DTL.TAG
                                             LEFT OUTER JOIN dbo.SALA_DTL AS SALA_DTL_2 ON dbo.HEAD_BACK_ANBAR.sgn3usid=SALA_DTL_2.IDD
                                             LEFT OUTER JOIN dbo.SALA_DTL AS SALA_DTL_1 ON dbo.HEAD_BACK_ANBAR.sgn2usid=SALA_DTL_1.IDD
                                             LEFT OUTER JOIN dbo.SALA_DTL ON dbo.HEAD_BACK_ANBAR.SGN1usid=dbo.SALA_DTL.IDD
                                             LEFT OUTER JOIN dbo.STUF_DEF AS STUF_DEF_1
                                                             INNER JOIN dbo.OTHER_DTL_SUB ON STUF_DEF_1.CODE=dbo.OTHER_DTL_SUB.CODE ON dbo.INVO_LST.CODE=dbo.OTHER_DTL_SUB.CODE AND dbo.INVO_LST.NUMBER=dbo.OTHER_DTL_SUB.NUMBER AND dbo.INVO_LST.TAG=dbo.OTHER_DTL_SUB.TAGG
                                             LEFT OUTER JOIN dbo.CUST_HESAB ON dbo.HEAD_BACK_ANBAR.CUST_NO=dbo.CUST_HESAB.hes
                                             LEFT OUTER JOIN dbo.TCOD_VAHEDS ON dbo.INVO_LST.VAHED_K=dbo.TCOD_VAHEDS.CODE ON dbo.STUF_DEF.CODE=dbo.INVO_LST.CODE) AS DRVD_TBL
                  WHERE NUMBER={NUMBER} AND DRVD_TBL.TAG={TAG}
                  "));
            }
            else //دنافراز
            {
                #region MAYBE_LATER
                //این کد کامنت شده رو بعدا اگر سر واحد توی دنافراز مشکل داشت , بیا جایگزین بکن
                //چون میاد روی عنوان متنی نام کالا رو میاره و اجازه میده جستجو فازی روش انجام بشه تا معادل واحد مودیانش پیدا بشه , برای کالا هایی که چندین واحد دارند
                {
                    //L_DRV_TBL_US.AddRange(dbms.DoGetDataSQL<DRV_TBL>($@"SELECT        dbo.HEAD_LST.NUMBER, dbo.HEAD_LST.TAG, dbo.HEAD_LST.DATE_N, dbo.INVO_LST.MABL, dbo.INVO_LST.MABL_K, dbo.INVO_LST.N_MOIN, dbo.INVO_LST.MABL_K - dbo.INVO_LST.N_MOIN AS mabkbt, 
                    //                dbo.INVO_LST.IMBAA, dbo.INVO_LST.MABL_K - dbo.INVO_LST.N_MOIN + dbo.INVO_LST.IMBAA AS mabkn, dbo.CUST_HESAB.MCODEM, dbo.CUST_HESAB.tob, dbo.INVO_LST.CODE, dbo.STUF_DEF.sstid, dbo.STUF_DEF.mu, 
                    //                dbo.TCOD_VAHEDS.NAMES AS VNAMES, ISNULL(dbo.STUF_DEF.NAME, N' ') + N' ' + ISNULL(dbo.INVO_LST.MANDAH, N' ') AS KALA, dbo.INVO_LST.MEGHk, dbo.STUF_DEF.vra, dbo.CUST_HESAB.ECODE,dbo.INVO_LST.MEGH_MAR, dbo.INVO_LST.N_KOL, dbo.INVO_LST.JAY
                    //                FROM            dbo.HEAD_LST INNER JOIN
                    //                                         dbo.INVO_LST ON dbo.HEAD_LST.NUMBER = dbo.INVO_LST.NUMBER AND dbo.HEAD_LST.TAG = dbo.INVO_LST.TAG INNER JOIN
                    //                                         dbo.CUST_HESAB ON dbo.HEAD_LST.CUST_NO = dbo.CUST_HESAB.hes INNER JOIN
                    //                                         dbo.STUF_DEF ON dbo.INVO_LST.CODE = dbo.STUF_DEF.CODE LEFT OUTER JOIN
                    //                                         dbo.TCOD_VAHEDS ON dbo.INVO_LST.VAHED_K = dbo.TCOD_VAHEDS.CODE
                    //                WHERE        (dbo.HEAD_LST.NUMBER = {NUMBER}) AND (dbo.HEAD_LST.TAG = {TAG})
                    //                   "));
                }
                #endregion

                L_DRV_TBL_US.AddRange(dbms.DoGetDataSQL<DRV_TBL>($@"SELECT        dbo.HEAD_LST.NUMBER, dbo.HEAD_LST.TAG, dbo.HEAD_LST.DATE_N, dbo.INVO_LST.MABL, dbo.INVO_LST.MABL_K, dbo.INVO_LST.N_MOIN, dbo.INVO_LST.MABL_K - dbo.INVO_LST.N_MOIN AS mabkbt, 
                                    dbo.INVO_LST.IMBAA, dbo.INVO_LST.MABL_K - dbo.INVO_LST.N_MOIN + dbo.INVO_LST.IMBAA AS mabkn, dbo.CUST_HESAB.MCODEM, dbo.CUST_HESAB.tob, dbo.INVO_LST.CODE, dbo.STUF_DEF.sstid, dbo.STUF_DEF.mu, 
                                    ISNULL(dbo.STUF_DEF.NAME, N' ') + N' ' + ISNULL(dbo.INVO_LST.MANDAH, N' ') AS KALA, dbo.INVO_LST.MEGHk, dbo.STUF_DEF.vra, dbo.CUST_HESAB.ECODE,dbo.INVO_LST.MEGH_MAR, dbo.INVO_LST.N_KOL, dbo.INVO_LST.JAY
                                    FROM            dbo.HEAD_LST INNER JOIN
                                                             dbo.INVO_LST ON dbo.HEAD_LST.NUMBER = dbo.INVO_LST.NUMBER AND dbo.HEAD_LST.TAG = dbo.INVO_LST.TAG INNER JOIN
                                                             dbo.CUST_HESAB ON dbo.HEAD_LST.CUST_NO = dbo.CUST_HESAB.hes INNER JOIN
                                                             dbo.STUF_DEF ON dbo.INVO_LST.CODE = dbo.STUF_DEF.CODE
                                    WHERE        (dbo.HEAD_LST.NUMBER = {NUMBER}) AND (dbo.HEAD_LST.TAG = {TAG})
                                       "));
            }

            var list_extendedUnits = dbms.DoGetDataSQL<TCOD_VAHED_EXTENDED>("SELECT IDD,NAME_MO FROM dbo.TCOD_VAHED_EXTENDED").ToList();

            var _contin = true;
            // چک کن واحد و شناسه کالا درست باشه
            foreach (var item in L_DRV_TBL_US)
            {
                if (string.IsNullOrEmpty(item.sstid))
                {
                    CL_ERRLST.ERROR_BODY_LST.Add(new CL_ERRLST.ER_BOD_MODEL { CODE = item.CODE, SSTID = item.sstid });
                    _contin = false;
                }

                // مقداردهی یا اصلاح واحد مودیان (mu) بر اساس نام واحد کالا
                item.mu = TheFunctions.GetMoadianUnitByName(item.VNAMES, list_extendedUnits, item.mu);

                if (string.IsNullOrEmpty(item.mu))
                {
                    CL_ERRLST.ERROR_BODY_LST.Add(new CL_ERRLST.ER_BOD_MODEL { CODE = item.CODE, MU = item.mu });
                    _contin = false;
                }
            }
            if (_contin is false)
            {
                return;
            }

            if (!L_DRV_TBL_US.Any())
            {
                throw new NullyExceptiony($"HEAD_LST not found for invoice{NUMBER}");
            }

            //ECODE = کداقتصادی
            //MCODEM = شماره ثبت|شناسه ملی|کد ملی

            string? src_ECODE = L_DRV_TBL_US.FirstOrDefault().ECODE; //10840014242 //11رقم باید باشه

            var _HEAD_EXTENDED = dbms.DoGetDataSQL<HEAD_LST_EXTENDED>($"SELECT * FROM dbo.HEAD_LST_EXTENDED WHERE NUMBER = {NUMBER} AND TGU = {TAG}").FirstOrDefault();
            if (_HEAD_EXTENDED is not null && OverrideIns is { } overrideIns)
            {
                _HEAD_EXTENDED.ins = overrideIns;
                _HEAD_EXTENDED.irtaxid = OverrideIrtaxid!;
            }

            if (_HEAD_EXTENDED?.inty is null)
            {
                throw new NullyExceptiony("HEAD_EXTENDED is null");
            }

            // ارسال دوبارهٔ صورتحساب اصلی با شماره مالیاتی تازه، اگر ارسال قبلی زنده باشد،
            // فاکتور را دو بار در کارپوشه می‌نشاند. هشدار است، نه بلاک (بخش ۱ CLAUDE.md).
            if ((_HEAD_EXTENDED.ins ?? 1) == 1)
            {
                var prior = MoadianRules.FindLiveOriginals(dbms, new[] { NUMBER }, TAG,
                    TaxURL == "https://tp.tax.gov.ir/req/api/");
                if (prior.Count > 0 &&
                    (OnValidationWarning == null ||
                     !AskUser($"{MoadianRules.DescribePriorSends(prior)}\n\nآیا با این وجود ادامه می‌دهید؟")))
                {
                    throw new NullyExceptiony($"ارسال فاکتور {NUMBER} لغو شد: قبلاً ارسال شده است.");
                }
            }

            //به تفکیک آدرس و شعبه طبق4 واحد زیر مجموعه سازمان
            var ROWDPEART = dbms.DoGetDataSQL<DEPART>($"SELECT * FROM dbo.DEPART WHERE DEPATMAN = (SELECT DEPATMAN FROM dbo.HEAD_LST WHERE TAG = {TAG} AND NUMBER = {NUMBER})").FirstOrDefault();
            if (ROWDPEART != null && ROWDPEART?.DEPATMAN != null)
            {
                //New Line Added : یکشنبه 7 مرداد 1403 ساعت 08:53 دقیقه

                if (ROWDPEART?.BBC != null)
                {
                    _HEAD_EXTENDED.bbc = ROWDPEART.BBC; //کد شعبه خریدار
                }
                if (ROWDPEART?.PCODE != null)
                {
                    _HEAD_EXTENDED.bpc = ROWDPEART.PCODE; //کد پستی خریدار
                }
            }

            ////جایگذاری و پر کردن دیتاهای مربوطه
            DateTime DtNowBase;
            string? src_taxid = null;
            long src_Indatim = 0;
            long src_Indati2m = 0;
            var iranTZ = TimeZoneInfo.FindSystemTimeZoneById("Iran Standard Time");
            var serverNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow + TokenLifeTime.ServerClockSkew, iranTZ);

            switch (_HEAD_EXTENDED.ins) //نوع صورت حساب
            {
                case 4: //از نوع برگشتی
                    var rDate = dbms.DoGetDataSQL<string>($"SELECT DATE_N FROM dbo.HEAD_LST_FBK WHERE NUMBER1 = {NUMBER}").FirstOrDefault();
                    DtNowBase = MoadianRules.ClampSameDayFutureToNow(TheFunctions.GetGregorianDateTime(rDate), serverNow);

                    src_taxid = taxService.RequestTaxId(MemoryID, DtNowBase);
                    src_Indatim = TaxService.ConvertDateToLong(DtNowBase);
                    break;

                case 2: //اصلاحی
                case 3: //یا ابطالی
                    DtNowBase = serverNow;

                    src_taxid = taxService.RequestTaxId(MemoryID, serverNow);
                    src_Indatim = TaxService.ConvertDateToLong(DtNowBase);
                    break;

                default:
                    DtNowBase = MoadianRules.ClampSameDayFutureToNow(TheFunctions.GetGregorianDateTime(L_DRV_TBL_US.First().DATE_N.ToString()), serverNow);

                    src_taxid = taxService.RequestTaxId(MemoryID, DtNowBase);
                    src_Indatim = TaxService.ConvertDateToLong(DtNowBase);
                    break;
            }
            bool allowArticle9 = AllowArticle9 || MoadianRules.AutoArticle9;
            if (!allowArticle9 && MoadianRules.IsArticle9(DtNowBase, serverNow) && OnArticle9Confirm != null)
            {
                int daysPassed = (int)Math.Floor((serverNow - DtNowBase).TotalDays);
                string a9Msg = MoadianRules.BuildArticle9WarningMessage(daysPassed: daysPassed) +
                               "\n\n• «ارسال با ماده ۹»: با Insr=1 و تاریخ ثبت جاری ارسال شود.\n" +
                               "• «ارسال عادی (بدون ماده ۹)»: بدون Insr ادامه یابد (ممکن است سامانه رد کند).\n" +
                               "• بستن پنجره (×): لغو کامل ارسال.";
                var decision = OnArticle9Confirm(a9Msg);
                string loggedDecision = decision switch
                {
                    Article9Decision.SendAsArticle9 => "ادامه با ماده ۹",
                    Article9Decision.SendNormalWithoutArticle9 => "ادامه عادی (بدون ماده ۹)",
                    _ => WarningLog.Cancelled
                };
                if (decision != Article9Decision.Cancel || !DeferWarningLogOnCancel)
                    WarningLog.Write(LogSource, NUMBER, TAG, MoadianRules.Article9WarningKind, a9Msg,
                        loggedDecision, WarningLog.IsMain(TaxURL));
                if (decision == Article9Decision.Cancel)
                    throw new NullyExceptiony("ارسال صورتحساب توسط کاربر لغو شد.");
                allowArticle9 = (decision == Article9Decision.SendAsArticle9);
            }
            int? insrValue = MoadianRules.ResolveInsr(DtNowBase, serverNow, allowArticle9);

            // ص۲۸ ردیف ۷: در ماده ۹ تاریخ ثبت باید لحظه جاری سرور باشد (هم در ارسال و هم در TAXDTL).
            src_Indati2m = (insrValue == 1)
                ? TaxService.ConvertDateToLong(serverNow)
                : TaxService.ConvertDateToLong(DtNowBase); //فیلدی صرفا برای مقایسه فاصله زمانی ثبت فاکتور تا مرحله ارسال توسط برنامه البته اینجا معنی نداره


            string ECODE_M = null; //کد اقتصادی : Tinb
            string CODEMELI_M = null; // کد ملی/ شناسه ملی : Bid
            if (_HEAD_EXTENDED?.inty is 1) // الگوی صورت حساب روی نوع اول است
            {
                int tobValue = L_DRV_TBL_US.FirstOrDefault()?.tob ?? 2;

                ECODE_M = string.IsNullOrWhiteSpace(src_ECODE) ? null : src_ECODE.Trim();
                // Bid فقط وقتی فرستاده می‌شود که شماره اقتصادی نداریم و باید از مسیر
                // جایگزین «شماره ملی + کد پستی» استفاده کنیم. تا امروز این فیلد هرگز
                // ارسال نشده و ۱۴۳۹۹ صورتحساب با آن خالی پذیرفته شده‌اند؛ پس روی مسیری
                // که کار می‌کند فیلد جدید اضافه نمی‌کنیم.
                CODEMELI_M = string.IsNullOrWhiteSpace(ECODE_M)
                    ? MoadianRules.SanitizeBid(tobValue, L_DRV_TBL_US.FirstOrDefault()?.MCODEM)
                    : null;

                // کنترل مشترک طبق جدول ۱۱ ص۳۳-۳۴.
                // نکته: شاخهٔ else قبلی «حقوقی» برچسب داشت ولی tob=3 (مشارکت مدنی) و
                // tob=4 (اتباع غیرایرانی) را هم می‌گرفت؛ اتباع غیرایرانی با شماره
                // اقتصادی ۱۴ رقمی به خطای «Over Length 11» می‌خورد و اصلاً ارسال نمی‌شد.
                if (!MoadianRules.ValidateBuyer(1, _HEAD_EXTENDED?.inp ?? 1, tobValue, ECODE_M, CODEMELI_M, _HEAD_EXTENDED?.bpc, out var buyerError))
                {
                    if (OnValidationWarning != null && AskUser($"{buyerError}\n\nآیا با این وجود ادامه می‌دهید؟"))
                    {
                        // کاربر آگاهانه ادامه داد
                    }
                    else
                    {
                        RecordFailedInvoiceLocal(NUMBER, TAG, buyerError);
                        throw new NullyExceptiony(buyerError);
                    }
                }

                // «حقیقی» ولی با نشانهٔ حقوقی (حوالهٔ ۱۰۲۴۲ یزدسپار). هشدار است، نه بلاک؛
                // بدون پرسنده فقط لاگ و ادامه (MoadianRules.LooksLikeLegalEntity).
                var _buyerRow = L_DRV_TBL_US.FirstOrDefault();
                if (MoadianRules.LooksLikeLegalEntity(tobValue, _buyerRow?.MCODEM, _buyerRow?.HESAB, out var entityWarning))
                {
                    bool _goOn = OnValidationWarning == null ||
                                 AskUser($"{entityWarning}\n\nآیا با این وجود ادامه می‌دهید؟");
                    if (OnValidationWarning == null)   // پرسیده‌ها را AskUser ثبت کرده است
                        WarningLog.Write(LogSource, NUMBER, TAG, "نوع شخص خریدار", entityWarning, WarningLog.NoPrompt, WarningLog.IsMain(TaxURL));
                    if (!_goOn)
                    {
                        RecordFailedInvoiceLocal(NUMBER, TAG, entityWarning);
                        throw new NullyExceptiony(entityWarning);
                    }
                }
            }

            if (_HEAD_EXTENDED?.inty is 1) // الگوی صورت حساب روی نوع اول است
            {
                //if (string.IsNullOrEmpty(CODEMELI_M))
                //{
                //    throw new NullyExceptiony("MCODE is null");
                //}
            }

            //New Edit Update Fields:
            // کد شعبه: سامانه با ^\d{4}$ کنترل می‌کند (ص۳۳) و همین علت خطای 0101504 بود.
            // مقدار نامعتبر به جای ارسالِ ناقص حذف می‌شود (این فیلد اختیاری است).
            _HEAD_EXTENDED.bbc = MoadianRules.NormalizeBranchCode(_HEAD_EXTENDED?.bbc);
            _HEAD_EXTENDED.sbc = MoadianRules.NormalizeBranchCode(_HEAD_EXTENDED?.sbc);


            //صادرات
            bool IsSaderaty7 = false;
            if (_HEAD_EXTENDED?.inp == 7) //الگوی صورتحساب
            {
                IsSaderaty7 = true;
            }
            else
            {
                _HEAD_EXTENDED.cut = null;
                _HEAD_EXTENDED.exr = null;
            }

            //محاسبه مجدد مبالغ جهت رفع اعشار
            #region FLOATFIXER 
            foreach (var item in L_DRV_TBL_US)
            {
                //1-MABL Cutter
                // توجه: گردکردن مبلغ واحد عمداً دست‌نخورده مانده است. تغییر آن مبالغ
                // ارسالی حدود ۳۰٪ ردیف‌ها را جابه‌جا می‌کند و تصمیم کسب‌وکاری است.
                item.MABL = Math.Truncate((decimal)item.MABL); // مبلغ
                                                               //2- TAKHFIF Cutter
                item.N_MOIN = Math.Truncate((decimal)item.N_MOIN); //مبلغ تخفیف

                // جایزه — فی باید مثبت بماند و کل مبلغ به صورت تخفیف ثبت شود.
                if (item.N_KOL == 100 || item.JAY > 0)
                {
                    item.MABL = 1;
                }

                // کنترل مقادیر صفر پایین‌تر و *بعد* از بازمحاسبه MABL_K انجام می‌شود؛
                // اینجا مقدار MABL_K هنوز کهنه است.

                if (_HEAD_EXTENDED.ins == 4)   //اگر از نوع برگشتی است
                {
                    item.MEGH_MAR = Math.Round((decimal)item.MEGH_MAR, 4);

                    // در برگشت از فروش باید «مقدار باقی‌مانده نزد خریدار» ارسال شود نه مقدار مرجوعی
                    var remaining = Math.Round((decimal)(item.MEGHk - item.MEGH_MAR), 4);

                    if (remaining < 0)
                    {
                        var retMsg = $"مقدار مرجوعی برای کالا بیشتر از مقدار فروش است (کالا: {item.KALA}).";
                        if (OnValidationWarning == null || !AskUser($"{retMsg}\n\nآیا با این وجود ادامه می‌دهید؟"))
                        {
                            RecordFailedInvoiceLocal(NUMBER, TAG, retMsg);
                            throw new NullyExceptiony(retMsg);
                        }
                        // کاربر آگاهانه ادامه داد: ردیف با مقدار منفی پایین‌تر توسط
                        // فیلتر MEGHk > 0 از فهرست حذف می‌شود و ارسال نمی‌گردد.
                    }

                    item.MEGHk = remaining; // مقدار کالا پس از کسر مرجوعی
                }
                else
                {
                    item.MEGHk = Math.Round((decimal)item.MEGHk, 4);
                }

                //3-MABL_K Calcute and Cut
                item.MABL_K = Math.Truncate((decimal)(item.MABL * item.MEGHk)); //مجموع مبلغ قبل از کسر تخفیف //Commented in 2024
                var ty = Convert.ToInt64((item.MABL * item.MEGHk));
                //double? MABLAHGH = item.MABL * item.MEGHk;
                //MABLAHGH = Math.Truncate((double)MABLAHGH);
                //item.MABL_K = Math.Round((double)(item.MABL * item.MEGHk)); //مجموع مبلغ قبل از کسر تخفیف //Added in 2024

                // جایزه
                if (item.N_KOL == 100 || item.JAY > 0)
                {
                    item.MABL_K = Math.Truncate((decimal)(item.MABL * item.MEGHk));
                    item.N_MOIN = item.MABL_K;
                }

                // کنترل مقادیر صفر — حالا که MABL_K بازمحاسبه شده.
                //   جدول ۳۱ ص۵۱ : am    > 0   (خطای 0103605)
                //   جدول ۳۴ ص۵۳ : fee   > 0   (خطای 0103705)
                //   جدول ۴۰ ص۵۸ : prdis > 0
                // در برگشت از فروش، ردیفِ کامل‌مرجوع مقدارش صفر می‌شود و پایین‌تر حذف
                // می‌گردد؛ پس فقط همان کنترلِ مقدار کنار گذاشته می‌شود، نه کنترل فی.
                {
                    string zeroProblem = null;
                    if (_HEAD_EXTENDED.ins != 4 && (item.MEGHk ?? 0) <= 0)
                        zeroProblem = $"تعداد/مقدار کالا/خدمت '{item.KALA}' ({item.MEGHk}) باید بزرگتر از صفر باشد";
                    else if ((item.MABL ?? 0) <= 0)
                        zeroProblem = $"مبلغ واحد کالا/خدمت '{item.KALA}' ({item.MABL}) باید بزرگتر از صفر باشد";
                    else if (_HEAD_EXTENDED.ins != 4 && (item.MABL_K ?? 0) <= 0)
                        zeroProblem = $"مبلغ قبل از تخفیف کالا/خدمت '{item.KALA}' ({item.MABL_K}) باید بزرگتر از صفر باشد";

                    if (zeroProblem != null)
                    {
                        if (OnValidationWarning != null)
                        {
                            if (!AskUser($"{zeroProblem}. آیا مایل به ادامه ارسال هستید؟"))
                            {
                                string errMsg = "ارسال فاکتور به دلیل انصراف کاربر در هشدار قیمت صفر لغو شد.";
                                RecordFailedInvoiceLocal(NUMBER, TAG, errMsg);
                                throw new NullyExceptiony(errMsg);
                            }
                        }
                        else
                        {
                            RecordFailedInvoiceLocal(NUMBER, TAG, zeroProblem);
                            throw new NullyExceptiony(zeroProblem + ".");
                        }
                    }
                }

                // جدول ۴۱ ص۵۹: تخفیف نباید از مبلغ قبل از تخفیف بیشتر باشد.
                // مبلغ را بی‌صدا تغییر نمی‌دهیم — فقط اطلاع می‌دهیم و تصمیم با کاربر است.
                //
                // در برگشت از فروش، ردیفِ کامل‌مرجوع مقدارش صفر می‌شود و پایین‌تر حذف
                // می‌گردد؛ تخفیف کهنه‌اش نباید هشدار بی‌مورد بسازد.
                if (!(_HEAD_EXTENDED.ins == 4) && (item.N_MOIN ?? 0) > (item.MABL_K ?? 0))
                {
                    var disMsg = $"تخفیف کالا/خدمت '{item.KALA}' ({item.N_MOIN}) از مبلغ قبل از تخفیف ({item.MABL_K}) بیشتر است.";
                    if (OnValidationWarning == null || !AskUser($"{disMsg}\n\nآیا با این وجود ادامه می‌دهید؟"))
                    {
                        RecordFailedInvoiceLocal(NUMBER, TAG, disMsg);
                        throw new NullyExceptiony(disMsg);
                    }
                }

                item.mabkbt = (item.MABL_K ?? 0) - (item.N_MOIN ?? 0);  //مجموع مبلغ پس از کسر تخفیف    //dbo.INVO_LST.MABL_K - dbo.INVO_LST.N_MOIN AS mabkbt

                if ((item.mabkbt ?? 0) > 0 && (item?.vra ?? 0) > 0 && (item.IMBAA ?? 0) <= 0) //نرخ درصد مالیات داره اما خود مبلغ مالیات نداره
                {
                    var vatMsg2 = $"کالا/خدمت '{item.KALA}' نرخ مالیات {item.vra}٪ دارد ولی مبلغ مالیاتش صفر است.";
                    if (OnValidationWarning == null || !AskUser($"{vatMsg2}\n\nآیا با این وجود ادامه می‌دهید؟"))
                    {
                        RecordFailedInvoiceLocal(NUMBER, TAG, vatMsg2);
                        throw new NullyExceptiony(vatMsg2);
                    }
                }

                //حاصلضرب مبلغ کالا پس از کسر تخفیفات و سایر مبالغ که در قانون اشاره شده در نرخ مالیات بر ارزش افزوده.
                if ((item.IMBAA ?? 0) > 0)
                {
                    item.IMBAA = Math.Truncate((decimal)((item.mabkbt ?? 0) * (item.vra ?? 0) / 100));
                }
                else if ((item.mabkbt ?? 0) <= 0)
                {
                    item.IMBAA = 0;
                }

                item.mabkn = (item.mabkbt ?? 0) + (item.IMBAA ?? 0); //مبلغ کل کالا /خدمت  // dbo.INVO_LST.MABL_K - dbo.INVO_LST.N_MOIN + dbo.INVO_LST.IMBAA AS mabkn

            }
            #endregion

            //پاک کردن مقدار کل هایی که صفر است به خاطر مرجوع کامل یک سطر
            if (_HEAD_EXTENDED.ins == 4) //اگر از نوع برگشتی است
            {
                L_DRV_TBL_US = L_DRV_TBL_US.Where(row => row.MEGHk > 0).ToList();

                if (!L_DRV_TBL_US.Any())
                {
                    var emptyMsg = $"صورت حساب برگشتی با شماره {NUMBER} پس از کسر اقلام مرجوعی کالای باقی‌مانده‌ای ندارد؛ معمولا برای برگشت کامل باید ابطالی ثبت شود.";
                    if (OnValidationWarning == null || !AskUser($"{emptyMsg}\n\nآیا با این وجود ادامه می‌دهید؟"))
                    {
                        RecordFailedInvoiceLocal(NUMBER, TAG, emptyMsg);
                        throw new NullyExceptiony(emptyMsg);
                    }
                }
            }

            var src_Sum_MABL_K = L_DRV_TBL_US.Sum(x => x.MABL_K);
            var src_Sum_N_MOIN = L_DRV_TBL_US.Sum(x => x.N_MOIN);
            var src_Sum_mabkbt = L_DRV_TBL_US.Sum(x => x.mabkbt);
            var src_Sum_IMBAA = L_DRV_TBL_US.Sum(x => x.IMBAA);
            var src_Sum_mabkn = L_DRV_TBL_US.Sum(x => x.mabkn);

            #region PrepareTheModel
            foreach (var item in L_DRV_TBL_US)
            {
                ////قطع اعشار از مبلغ قبل از تخفیف
                //var FMBLK = item.MEGHk * item.MABL;
                //item.MABL_K = (double?)Math.Floor((decimal)FMBLK);
                ////---------------------------------------------------------

                if (IsSaderaty7)
                {
                    _HEAD_EXTENDED.torv = src_Sum_mabkn;  //مجموع ارزش ریالی
                                                          //_HEAD_EXTENDED.exr //نرخ برابری ارز با ریال
                                                          //_HEAD_EXTENDED.cut //نوع ارز
                    DoGetwriteAppenLog($"_HEAD_EXTENDED.torv = {_HEAD_EXTENDED.torv}");

                    var SAA = (src_Sum_mabkn / _HEAD_EXTENDED.exr);
                    SAA = Math.Round((decimal)SAA, 4);
                    _HEAD_EXTENDED.tocv = SAA; //مجموع ارزش ارزی

                    DoGetwriteAppenLog($"_HEAD_EXTENDED.tocv = {_HEAD_EXTENDED.tocv}");

                    _HEAD_EXTENDED.ssrv = item.MABL; //ارزش ریالی کالا -----??????? or MABL_K

                    var AAK = (item.MABL / _HEAD_EXTENDED.exr);
                    AAK = Math.Round((decimal)AAK, 4);
                    _HEAD_EXTENDED.sscv = AAK; //ارزش ارزی کالا

                    DoGetwriteAppenLog($"_HEAD_EXTENDED.sscv = {_HEAD_EXTENDED.sscv}");
                }

                if (string.IsNullOrEmpty(_HEAD_EXTENDED?.crn) || _HEAD_EXTENDED.crn == "0") //New Line | 2024-05-07 سه شنبه - ۱۸ اردیبهشت ۱۴۰۳
                {
                    _HEAD_EXTENDED.crn = null; //شناسه یکتای ثبت قرار داد فروشنده
                }

                ////if (StarterInnoNumber == "1")
                ////{
                ////    StarterInnoNumber = NUMBER.ToString();
                ////}

                L_TAXDTL_US.Add(new TAXDTL
                {
                    //headz{
                    Taxid = src_taxid, //شماره منحصر به فرد مالیاتی
                    Indatim_Sec = src_Indatim, //تاریخ و زمان صدور صورت حساب - میلادی
                    Indati2m_Sec = src_Indati2m, //تاریخ و زمان ایجاد صورتحساب - میلادی
                    Inty = _HEAD_EXTENDED?.inty, //نوع صورت حساب // نوع اول , دوم , سوم
                    Inno = StarterInnoNumber, // سریال صورت حساب
                    Irtaxid = "", //شماره منحصر به فرد مالیاتی صورتحساب مرجع - برای اصلاح , ابطال , برگشت
                    Inp = _HEAD_EXTENDED.inp, //الگوی صورتحساب // الگوی:1 فروشالگوی:2 فروش ارزی الگوی:3 صورتحساب طلا، جواهر و پالتین
                    Ins = _HEAD_EXTENDED.ins, //موضوع صورتحساب //ابطالی , اصلاحی
                    Insr = insrValue, //قاعده ارسال (ماده ۹)
                    Tins = L_Baseknow_US.First().ECODE,/*"10840014242"*/ //WAS "MCODE" BEFORE //شماره اقتصادی فروشنده //توی نرم افزار شماره ثبت هم در درباره تهیه کنندگان زده
                    Tob = (item.tob is null ? 2 : item.tob), //نوع شخص خریدار
                    Bid = CODEMELI_M/*item.MCODEM*/, //شناسه ملی/ شماره ملی/ شناسه مشارکت مدنی/ کد فراگیر اتباع غیر ایرانی خریدار
                    Tinb = ECODE_M/*item.MCODEM*/, // شماره اقتصادی خریدار
                    Sbc = _HEAD_EXTENDED.sbc, //کد شعبه فروشنده
                    Bbc = (string.IsNullOrEmpty(_HEAD_EXTENDED.bbc) ? null : _HEAD_EXTENDED.bbc), //کد شعبه خریدار
                    Bpc = (string.IsNullOrEmpty(_HEAD_EXTENDED.bpc) ? null : _HEAD_EXTENDED?.bpc), //کد پستی خریدار
                    Ft = _HEAD_EXTENDED.ft, //نوع پرواز
                    Bpn = _HEAD_EXTENDED.bpn, //شماره گذرنامه خریدار
                    Scln = _HEAD_EXTENDED.scln, //شماره پروانه گمرکی
                    Scc = _HEAD_EXTENDED.scc, //کد گمرک محل اظهار فروشنده
                    Crn = (_HEAD_EXTENDED.crn), //شناسه یکتای ثبت قرار داد فروشنده
                    Billid = _HEAD_EXTENDED.billid, //شماره اشتراک/ شناسه قبض بهرهبردار
                    Tprdis = (decimal)src_Sum_MABL_K, //مجموع مبلغ قبل از کسر تخفیف
                    Tdis = (decimal)src_Sum_N_MOIN, //مجموع تخفیفات
                    Tadis = (decimal)src_Sum_mabkbt, // مجموع مبلغ پس از کسر تخفیف
                    Tvam = (decimal)src_Sum_IMBAA, // مجموع مالیات بر ارزش افزوده
                    Todam = _HEAD_EXTENDED.todam, // مجموع سایر مالیات، عوارض و وجوه قانونی
                    Tbill = (decimal)src_Sum_mabkn, //مجموع صورتحساب
                    Setm = _HEAD_EXTENDED.setm, //روش تسویه
                    Cap = _HEAD_EXTENDED.cap, //مبلغ پرداختی نقدی
                    Insp = _HEAD_EXTENDED.insp, //مبلغ نسیه
                    Tvop = _HEAD_EXTENDED.tvop, // مجموع سهم مالیات بر ارزش افزوده از پرداخت
                    Tax17 = _HEAD_EXTENDED.tax17,
                    Cdcd = _HEAD_EXTENDED.cdcd, // تاریخ کوتاژ اظهارنامه گمرکی
                    Tonw = _HEAD_EXTENDED.tonw, //مجموع وزن خالص
                    Torv = _HEAD_EXTENDED.torv, //مجموع ارزش ریالی
                    Tocv = _HEAD_EXTENDED.tocv, //مجموع ارزش ارزی

                    //head }

                    //body{
                    Sstid = item.sstid, //شناسه کالا/خدمت //CODE	STUF_DEF      
                    Sstt = item.KALA, //شرح کالا/خدمت //NAME	STUF_DEF
                    Mu = item.mu, //واحد اندازه گیری //VNAMES	TCOD_VAHEDS
                    Am = (decimal)item.MEGHk,//تعداد/مقدار //MEGH	INVO_LST
                    Fee = (decimal)item.MABL, //مبلغ واحد //MABL	INVO_LST
                    Cfee = 0, //میزان ارز
                    Cut = (string.IsNullOrEmpty(_HEAD_EXTENDED?.cut) ? null : _HEAD_EXTENDED?.cut), //نوع ارز
                    Exr = (_HEAD_EXTENDED?.exr is null ? null : _HEAD_EXTENDED?.exr), //نرخ برابری ارز با ریال
                    Prdis = (decimal)item.MABL_K, //مبلغ قبل از تخفیف //MABL_K	INVO_LST
                    Dis = (decimal)item.N_MOIN, //مبلغ تخفیف //N_MOIN	INVO_LST
                    Adis = (decimal)(item.MABL_K - item.N_MOIN), //مبلغ بعد از تخفیف //Sum(INVO_LST.MABL_K - INVO_LST.N_MOIN AS mabkbt)	INVO_LST
                    Vra = (decimal)item.vra, //نرخ مالیات بر ارزش افزوده
                    Vam = (decimal)item.IMBAA, //مبلغ مالیات بر ارزش افزوده //IMBAA	 INVO_LST
                    Odt = "0", //موضوع سایر مالیات و عوارض
                    Odr = 0, //نرخ سایر مالیات و عوارض
                    Odam = 0, //مبلغ سایر مالیات و عوارض
                    Olt = "0", //موضوع سایر وجوه قانونی
                    Olr = 0, //نرخ سایر وجوه قانونی
                    Olam = 0, //مبلغ سایر وجوه قانونی
                    Consfee = 0, //اجرت ساخت
                    Spro = 0, //سود فروشنده
                    Bros = 0, //حق العمل
                    Tcpbs = 0, //جمع کل اجرت , حق العمل و سود
                    Cop = 0, //سهم نقدی از پرداخت
                    Vop = 0, //سهم ارزش افزوده از پرداخت
                    Bsrn = null, //شناسه یکتای ثبت قرارداد حق العملکاری
                    Tsstam = (decimal)item.mabkn, //مبلغ کل کالا/خدمت //MABL_K	INVO_LST
                    Nw = 0, //وزن خالص
                    Ssrv = 0, //ارزش ریالی کالا
                    Sscv = 0 //ارزش ارزی کالا
                             //body}
                });
            }

            string irtaxid_RefNum_cancel = null;
            if (L_TAXDTL_US.First().Ins == 3)   //اگر از نوع ابطالی است
            {
                if (!string.IsNullOrEmpty(_HEAD_EXTENDED.irtaxid))
                {
                    irtaxid_RefNum_cancel = _HEAD_EXTENDED.irtaxid;
                }
                else
                {
                    throw new NullyExceptiony("irtaxid is null");
                }
            }

            if (L_TAXDTL_US.First().Ins == 4)   //اگر از نوع برگشتی است
            {
                if (!string.IsNullOrEmpty(_HEAD_EXTENDED.irtaxid))
                {
                    irtaxid_RefNum_cancel = _HEAD_EXTENDED.irtaxid;
                }
                else
                {
                    throw new NullyExceptiony("irtaxid is null");
                }
            }

            if (L_TAXDTL_US.First().Ins == 2)   //اگر از نوع اصلاحی است
            {
                if (!string.IsNullOrEmpty(_HEAD_EXTENDED.irtaxid))
                {
                    irtaxid_RefNum_cancel = _HEAD_EXTENDED.irtaxid;
                }
                else
                {
                    throw new NullyExceptiony("irtaxid is null");
                }
            }

            #region صورتحساب ارجاعی چیزی را عوض نکند که سامانه نمی‌پذیرد
            // ص۱۵ بند ۱: «نوع و الگوی صورتحساب، اقلام اطلاعاتی مربوط به خریدار، شناسه
            // کالا/خدمت و نرخ مالیات بر ارزش افزوده غیر قابل اصلاح بوده و برای اصلاح
            // آن‌ها می‌بایست صورتحساب مرجع ابطال و صورتحساب جدید صادر گردد.»
            //
            // بدون این هشدار، کاربر هیچ نشانه‌ای نمی‌بیند: سامانه سند را می‌پذیرد،
            // مقادیر تازه را دور می‌اندازد و «موفق» می‌گوید. آبادیس ۱۴۰۵/۰۷/۲۳ —
            // ۱۴ صورتحساب با همین الگو، همه «موفق» و همه بی‌اثر.
            //
            // ابطالی (Ins=3) اینجا نمی‌آید: نوع و الگویش خودشان خارج از الگو هستند
            // (ص۳۰ جدول ۱۰ بند ۳) و بدنه هم لازم ندارد.
            var _firstRow = L_TAXDTL_US.First();
            if ((_firstRow.Ins == 2 || _firstRow.Ins == 4) && !string.IsNullOrWhiteSpace(irtaxid_RefNum_cancel))
            {
                try
                {
                    // مقادیر مؤثر مرجع، نه ردیف خامش: اگر مرجع خودش اصلاحیِ بی‌اثر بوده، ردیفش
                    // مقدار فرستاده‌شده را دارد نه آنچه سامانه نگه داشت (MoadianRules.ResolveEffectiveIdentity).
                    var _refRow = MoadianRules.ResolveEffectiveIdentity(dbms, irtaxid_RefNum_cancel);

                    if (_refRow is not null &&
                        !MoadianRules.ValidateReferenceConsistency(
                            Convert.ToInt32(_firstRow.Ins),
                            _firstRow.Inty, _firstRow.Inp, _firstRow.Tinb, _firstRow.Bid, _firstRow.Bpc,
                            _refRow.Inty, _refRow.Inp, _refRow.Tinb, _refRow.Bid, _refRow.Bpc,
                            out var _refWarning))
                    {
                        // هشدار است نه بلاک: سامانه ثبات ندارد و قاعده ممکن است عوض شود. اگر کسی
                        // نیست که بپرسیم (میزبان بی‌پنجره بدون Confirm)، فقط ثبت در لاگ و ادامه.
                        bool _goOn = OnValidationWarning == null ||
                                     AskUser($"{_refWarning}\n\nآیا با این وجود ادامه می‌دهید؟");
                        if (OnValidationWarning == null)   // پرسیده‌ها را AskUser ثبت کرده است
                            WarningLog.Write(LogSource, NUMBER, TAG, "ارجاعیِ ناسازگار با مرجع", _refWarning, WarningLog.NoPrompt, WarningLog.IsMain(TaxURL));
                        if (!_goOn)
                            throw new NullyExceptiony(_refWarning);
                    }
                }
                catch (NullyExceptiony) { throw; }
                catch (Exception _refEx)
                {
                    // نرسیدن به ردیف مرجع نباید جلوی ارسال را بگیرد — این فقط یک هشدار است.
                    DoGetwriteAppenLog($"ValidateReferenceConsistency skipped: {_refEx.Message}");
                }
            }
            #endregion

            TaxModel.InvoiceModel.Header header = new TaxModel.InvoiceModel.Header();
            header.Taxid = L_TAXDTL_US.First().Taxid; //شماره منحصر به فرد مالیاتی
            header.Indatim = (long)L_TAXDTL_US.First().Indatim_Sec; //تاریخ و زمان صدور صورتحساب (میلادی)

            // تاریخ و زمان ثبت صورتحساب (Indati2m) پیش‌تر با توجه به insrValue روی TAXDTL هم تنظیم شده است.
            header.Indati2m = (long)L_TAXDTL_US.First().Indati2m_Sec; //تاریخ و زمان ایجاد صورتحساب (میلادی)

            header.Inty = Convert.ToInt32(L_TAXDTL_US.First().Inty); //(انواع صورتحساب الکترونیکی 1و2و3) نوع صورتحساب
            header.Inno = L_TAXDTL_US.First().Inno; //سریال صورتحساب  //NUMBER	 HEAD_LST
            //header.Irtaxid = L_TAXDTL_US.First().Irtaxid; //شماره منحصر به فرد مالیاتی صورتحساب مرجع
            header.Irtaxid = irtaxid_RefNum_cancel; //شماره منحصر به فرد مالیاتی صورتحساب مرجع
            header.Inp = Convert.ToInt32(L_TAXDTL_US.First().Inp); //الگوی صورتحساب
            header.Ins = Convert.ToInt32(L_TAXDTL_US.First().Ins); //موضوع صورتحساب
            header.Insr = L_TAXDTL_US.First().Insr;
            header.Tins = L_TAXDTL_US.First().Tins; //شماره اقتصادی فروشنده //ECODE SAZMAN ******************************************************************************************
            header.Tob = Convert.ToInt32(L_TAXDTL_US.First().Tob); //نوع شخص خریدار
            header.Bid = L_TAXDTL_US.First().Bid; //شماره/شناسه ملی/شناسه مشارکت مدنی/کد فراگیر خریدار //MCODEM	SAZMAN
            header.Tinb = L_TAXDTL_US.First().Tinb; //شماره اقتصادی خریدار //ECODE CUST_HESAB
            header.Sbc = L_TAXDTL_US.First().Sbc; //کد شعبه فروشنده //MCODEM	CUST_HESAB
            header.Bbc = L_TAXDTL_US.First().Bbc; //کد شعبه خریدار
            header.Bpc = L_TAXDTL_US.First().Bpc; //کد پستی خریدار
            header.Ft = Convert.ToInt32(L_TAXDTL_US.First().Ft); //نوع پرواز
            //header.Bpn = L_TAXDTL_US.First().Bpn; //شماره گذرنامه خریدار
            header.Scln = L_TAXDTL_US.First().Scln; //شماره پروانه گمرکی فروشنده
            //header.Scc = L_TAXDTL_US.First().Scc; //کد گمرک محل اظهار
            header.Crn = L_TAXDTL_US.First().Crn; //شناسه یکتای ثبت قرارداد فروشنده
            header.Billid = L_TAXDTL_US.First().Billid; //شماره اشتراک/شناسه قبض بهره بردار
            header.Tprdis = Convert.ToDecimal(L_TAXDTL_US.First().Tprdis); //مجموع مبلغ قبل از کسر تخفیف //INVO_LST	Sum(MABL_K)
            header.Tdis = Convert.ToDecimal(L_TAXDTL_US.First().Tdis); //مجموع تخفیفات //INVO_LST	Sum(N_MOIN)
            header.Tadis = Convert.ToDecimal(L_TAXDTL_US.First().Tadis); //مجموع مبلغ پس از کسر تخفیف //INVO_LST 	Sum(INVO_LST.MABL_K - INVO_LST.N_MOIN AS mabkbt)
            header.Tvam = Convert.ToDecimal(L_TAXDTL_US.First().Tvam); //مجموع مالیات بر ارزش افزوده //INVO_LST	Sum(IMBAA)
            header.Todam = Convert.ToDecimal(L_TAXDTL_US.First().Todam); //مجموع سایر مالیات , عوارض و وجوه قانونی
            header.Tbill = Convert.ToDecimal(L_TAXDTL_US.First().Tbill); //مجموع صورت حساب //mabkn	INVO_LST.MABL_K-INVO_LST.N_MOIN+INVO_LST.IMBAA AS mabkn
            header.Setm = Convert.ToInt32(L_TAXDTL_US.First().Setm); //روش تسویه
            header.Cap = Convert.ToDecimal(L_TAXDTL_US.First().Cap); //مبلغ پرداختی نقدی
            header.Insp = Convert.ToDecimal(L_TAXDTL_US.First().Insp); //مبلغ پرداختی نسیه
            header.Tvop = Convert.ToDecimal(L_TAXDTL_US.First().Tvop); //مجموع سهم مالیات بر ارزش افزوده از پرداخت
            header.Tax17 = Convert.ToDecimal(L_TAXDTL_US.First().Tax17); //مالیات موضوع ماده 17
            header.Cdcd = Convert.ToInt32(L_TAXDTL_US.First().Cdcd); //تاریخ کوتاژ اظهارنامه گمرکی
            header.Tonw = Convert.ToDecimal(L_TAXDTL_US.First().Tonw); //مجموع وزن خالص
            header.Torv = Convert.ToDecimal(L_TAXDTL_US.First().Torv); //مجموع ارزش ریالی
            header.Tocv = Convert.ToDecimal(L_TAXDTL_US.First().Tocv); //مجموع ارزش ارزی

            List<TaxModel.InvoiceModel.Body>? bodies = new List<TaxModel.InvoiceModel.Body>();
            foreach (var item in L_TAXDTL_US)
            {
                bodies.Add(new TaxModel.InvoiceModel.Body
                {
                    Sstid = item.Sstid, //شناسه کالا/خدمت //CODE	STUF_DEF      
                    Sstt = item.Sstt, //شرح کالا/خدمت //NAME	STUF_DEF
                    Mu = item.Mu, //واحد اندازه گیری //VNAMES	TCOD_VAHEDS
                    Am = Convert.ToDecimal(item.Am),//تعداد/مقدار //MEGH	INVO_LST
                    Fee = Convert.ToDecimal(item.Fee), //مبلغ واحد //MABL	INVO_LST
                    Cfee = Convert.ToDecimal(item.Cfee), //میزان ارز
                    Cut = item.Cut, //نوع ارز
                    Exr = Convert.ToDecimal(item.Exr), //نرخ برابری ارز با ریال
                    Prdis = Convert.ToDecimal(item.Prdis), //مبلغ قبل از تخفیف //MABL_K	INVO_LST
                    Dis = Convert.ToDecimal(item.Dis), //مبلغ تخفیف //N_MOIN	INVO_LST
                    Adis = Convert.ToDecimal(item.Adis), //مبلغ بعد از تخفیف //Sum(INVO_LST.MABL_K - INVO_LST.N_MOIN AS mabkbt)	INVO_LST
                    Vra = Convert.ToDecimal(item.Vra), //نرخ مالیات بر ارزش افزوده
                    Vam = Convert.ToDecimal(item.Vam), //مبلغ مالیات بر ارزش افزوده //IMBAA	 INVO_LST
                    Odt = item.Odt, //موضوع سایر مالیات و عوارض
                    Odr = Convert.ToDecimal(item.Odr), //نرخ سایر مالیات و عوارض
                    Odam = Convert.ToDecimal(item.Odam), //مبلغ سایر مالیات و عوارض
                    Olt = item.Olt, //موضوع سایر وجوه قانونی
                    Olr = Convert.ToDecimal(item.Olr), //نرخ سایر وجوه قانونی
                    Olam = Convert.ToDecimal(item.Olam), //مبلغ سایر وجوه قانونی
                    Consfee = Convert.ToDecimal(item.Consfee), //اجرت ساخت
                    Spro = Convert.ToDecimal(item.Spro), //سود فروشنده
                    Bros = Convert.ToDecimal(item.Bros), //حق العمل
                    Tcpbs = Convert.ToDecimal(item.Tcpbs), //جمع کل اجرت , حق العمل و سود
                    Cop = Convert.ToDecimal(item.Cop), //سهم نقدی از پرداخت
                    Vop = Convert.ToDecimal(item.Vop), //سهم ارزش افزوده از پرداخت
                    Bsrn = item.Bsrn, //شناسه یکتای ثبت قرارداد حق العملکاری
                    Tsstam = Convert.ToDecimal(item.Tsstam), //مبلغ کل کالا/خدمت //MABL_K	INVO_LST
                    Nw = Convert.ToDecimal(item.Nw), //وزن خالص
                    Ssrv = Convert.ToDecimal(item.Ssrv), //ارزش ریالی کالا
                    Sscv = Convert.ToDecimal(item.Sscv) //ارزش ارزی کالا
                });
            }

            List<TaxModel.InvoiceModel.Payment>? payments = new List<TaxModel.InvoiceModel.Payment>();
            #endregion

            #region JSON_LOG
            try
            {
                string directoryPath = @"C:\CORRECT\SENTS";
                if (!Directory.Exists(directoryPath))
                {
                    Directory.CreateDirectory(directoryPath);
                }
                // Create a custom JSON object to hold header, bodies, and payments
                var jsonObject = new
                {
                    Header = header,
                    Bodies = bodies,
                    Payments = payments
                };

                // Serialize the custom JSON object to JSON
                string jsonData = JsonSerializer.Serialize(jsonObject);
                // Define the file path for the combined JSON file
                string combinedFilePath = Path.Combine(directoryPath, $"{DateTime.Now.ToString("yyyy-mm-dd-ss-fff")}-Combined.json");

                File.WriteAllText(combinedFilePath, jsonData);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error: " + ex.Message);
            }
            #endregion

            //به کدام سامانه ارسال شده
            byte _apitypesent = 0;
            // [1 | True] = Main
            // [0 | False] = SandBox Testy
            if (CL_MOADIAN.TaxURL is "https://tp.tax.gov.ir/req/api/") // اگر روی اصلیه
                _apitypesent = 1;
            else
                _apitypesent = 0;

            // uid را خودمان می‌سازیم و پیش از ارسال روی ردیف‌ها می‌گذاریم، تا اگر پاسخ نرسید
            // (UNKNOWN) هنوز کلیدی برای استعلام داشته باشیم — CL_ESTELAM.ResolveUnknownByUid.
            // قبلاً uid را SDK می‌ساخت و با نرسیدن پاسخ گم می‌شد؛ ردیف UNKNOWN هیچ راهی برای
            // تعیین تکلیف در برنامه نداشت (آبادیس، فاکتور ۱۰۶۴).
            var sendUid = Guid.NewGuid().ToString();
            for (int i = 0; i < L_TAXDTL_US.Count; i++)
                L_TAXDTL_US[i].UID = sendUid;

            CL_ScriptUpdateDB.EnsureTaxDtlInsrColumn(dbms);
            TaxModel.SendInvoicesModel sendInvoicesModel;
            try
            {
                sendInvoicesModel = taxService.SendInvoices(header, bodies, payments, sendUid);
            }
            catch (Exception sendEx) when (MoadianRules.IsOutcomeUnknown(sendEx))
            {
                // جواب نرسید: شاید سامانه صورتحساب را گرفته باشد. قبلاً اینجا هیچ ردی
                // نمی‌ماند و ارسال بعدی با شماره مالیاتی تازه می‌رفت. حالا همان ردیف‌ها با
                // وضعیت UNKNOWN ثبت می‌شوند، مثل ارسال گروهی، تا ارسال بعدی هشدار بدهد.
                RecordUnknownSend(_apitypesent, sendEx);
                throw new NullyExceptiony(
                    $"پاسخ سامانه برای فاکتور {NUMBER} نرسید و معلوم نیست صورتحساب ثبت شده یا نه.\n\n" +
                    $"شماره مالیاتی: {header.Taxid}\n\n" +
                    "پیش از ارسال دوباره، این شماره مالیاتی را در کارپوشه جستجو کنید. " +
                    "اگر آنجا هست، دوباره نفرستید.\n\n" +
                    $"جزئیات: {sendEx.Message}", sendEx);
            }
            //CL_Generaly.DoGetwriteAppenLog("sendInvoicesModel Passed");

            //بروز رسانی کد های رهگیری در لیست سی شارپ
            for (int i = 0; i < L_TAXDTL_US.Count; i++)
            {
                L_TAXDTL_US[i].UID = sendInvoicesModel.Uid;
                L_TAXDTL_US[i].RefrenceNumber = sendInvoicesModel.ReferenceNumber;
            }


            FactorInfoSent.NUMBER = CL_MOADIAN.NUMBER.ToString();
            FactorInfoSent.ReferenceNumber = sendInvoicesModel.ReferenceNumber;
            FactorInfoSent.TaxID = sendInvoicesModel.TaxId;

            CL_Generaly.WriteRecordText($@"
                                             -----------------------------------------------------------------
                                             زمان : {DateTime.Now}
                                             شماره فاکتور : {NUMBER}
                                             شماره مالیاتی صورت حساب : {sendInvoicesModel.TaxId}
                                             شناسه (رهگیری) صورت حساب مودیان: {sendInvoicesModel.ReferenceNumber}
                                             -----------------------------------------------------------------");

            try
            {
                //{ درج در جدول مالیات در دیتابیس 
                InsertTaxRows("PENDING", _apitypesent);
                //آماده سازی داده ها }
            }
            catch (Exception ex)
            {
                CL_Generaly.DoGetwriteAppenLog($"Message : {ex.Message} \n\n {ex}");

                // صورتحساب به سامانه رفته ولی در دیتابیس ثبت نشد. بدون فایل بازیابی،
                // شماره مالیاتی و کد رهگیری گم می‌شوند.
                MoadianRules.WriteRecoveryFile(new
                {
                    SavedAt = DateTime.Now,
                    Reason = "ارسال تکی: ارسال به سامانه انجام شد اما ثبت در دیتابیس ناموفق بود",
                    Taxid = sendInvoicesModel.TaxId,
                    sendInvoicesModel.ReferenceNumber,
                    sendInvoicesModel.Uid,
                    NUMBER,
                    TAG,
                    ApiTypeSent = _apitypesent,
                    DbError = ex.Message
                });

                throw new NullyExceptiony(
                    "صورتحساب به سامانه ارسال شد اما ثبت آن در دیتابیس ناموفق بود.\n\n" +
                    $"شماره مالیاتی: {sendInvoicesModel.TaxId}\nکد رهگیری: {sendInvoicesModel.ReferenceNumber}\n\n" +
                    "اطلاعات در پوشه " + MoadianRules.RecoveryDirectory + " ذخیره شد. " +
                    "لطفاً قبل از هر ارسال مجدد، وضعیت این کد رهگیری را استعلام کنید.");
            }


            try
            {
                Thread.Sleep(10_000);
                //پیگیری
                TheFunctions.TrackingCodeInquiry(sendInvoicesModel.ReferenceNumber, MemoryID, privateKey, TaxURL, NUMBER, TAG, IDD_OF_TAXDTL, taxService);
            }
            catch (Exception) { /*OnErrorResumeNext*/ }

            // درج ردیف‌های TAXDTL. هم مسیر موفق (PENDING) و هم جواب‌نرسیده (UNKNOWN) از همین
            // استفاده می‌کنند تا ستون‌ها و نوع داده‌ها یکی بمانند.
            void InsertTaxRows(string status, byte _apitypesent)
            {
                foreach (var src_item in L_TAXDTL_US)
                {
                    IDD_OF_TAXDTL = TheFunctions.GetNewIDD();

                    const string insertSql = @"INSERT INTO dbo.TAXDTL (
Taxid, Indatim, Indati2m, Indatim_Sec, Indati2m_Sec, Inty, Inno, Irtaxid, Inp, Ins, Insr, Tins, Tob, Bid, Tinb, Sbc, Bpc, Ft, Bpn, Scln, Scc, Crn, Billid, Tprdis, Tdis, Tadis, Tvam, Todam, Tbill, Setm, Cap, Insp, Tvop, Tax17, Cdcd, Tonw, Torv, Tocv, Sstid, Sstt, Mu, Am, Fee, Cfee, Cut, Exr, Prdis, Dis, Adis, Vra, Vam, Odt, Odr, Odam, Olt, Olr, Olam, Consfee, Spro, Bros, Tcpbs, Cop, Vop, Bsrn, Tsstam, Nw, Ssrv, Sscv, IDD, UID, RefrenceNumber, TheStatus, ApiTypeSent, SentTaxMemory, NUMBER, TAG, DATE_N)
VALUES (@Taxid, @Indatim, @Indati2m, @Indatim_Sec, @Indati2m_Sec, @Inty, @Inno, @Irtaxid, @Inp, @Ins, @Insr, @Tins, @Tob, @Bid, @Tinb, @Sbc, @Bpc, @Ft, @Bpn, @Scln, @Scc, @Crn, @Billid, @Tprdis, @Tdis, @Tadis, @Tvam, @Todam, @Tbill, @Setm, @Cap, @Insp, @Tvop, @Tax17, @Cdcd, @Tonw, @Torv, @Tocv, @Sstid, @Sstt, @Mu, @Am, @Fee, @Cfee, @Cut, @Exr, @Prdis, @Dis, @Adis, @Vra, @Vam, @Odt, @Odr, @Odam, @Olt, @Olr, @Olam, @Consfee, @Spro, @Bros, @Tcpbs, @Cop, @Vop, @Bsrn, @Tsstam, @Nw, @Ssrv, @Sscv, @IDD, @UID, @RefrenceNumber, @TheStatus, @ApiTypeSent, @SentTaxMemory, @NUMBER, @TAG, @DATE_N);";

                    var p = new
                    {
                        Taxid = SafeString(src_item.Taxid, 22),
                        Indatim = (DateTime?)null,
                        Indati2m = (DateTime?)null,
                        src_item.Indatim_Sec,
                        src_item.Indati2m_Sec,
                        src_item.Inty,
                        Inno = SafeString(src_item.Inno, 10),
                        Irtaxid = SafeString(irtaxid_RefNum_cancel, 22), //src_item.Irtaxid
                        src_item.Inp,
                        src_item.Ins,
                        src_item.Insr,
                        Tins = SafeString(src_item.Tins, 14),
                        src_item.Tob,
                        Bid = SafeString(src_item.Bid, 12),
                        Tinb = SafeString(src_item.Tinb, 14) ?? string.Empty,
                        Sbc = SafeString(src_item.Sbc, 10),
                        Bpc = SafeString(src_item.Bpc, 10),
                        src_item.Ft,
                        Bpn = SafeString(src_item.Bpn, 9),
                        Scln = SafeString(src_item.Scln, 14),
                        Scc = SafeString(src_item.Scc, 5),
                        Crn = SafeString(src_item.Crn, 12),
                        Billid = SafeString(src_item.Billid, 19),
                        src_item.Tprdis,
                        src_item.Tdis,
                        src_item.Tadis,
                        src_item.Tvam,
                        src_item.Todam,
                        src_item.Tbill,
                        src_item.Setm,
                        src_item.Cap,
                        src_item.Insp,
                        src_item.Tvop,
                        src_item.Tax17,
                        src_item.Cdcd,
                        src_item.Tonw,
                        src_item.Torv,
                        src_item.Tocv,
                        Sstid = SafeString(src_item.Sstid, 13),
                        Sstt = SafeString(src_item.Sstt, 400),
                        Mu = SafeDecimal(src_item.Mu),
                        src_item.Am,
                        src_item.Fee,
                        src_item.Cfee,
                        Cut = SafeString(src_item.Cut, 3),
                        src_item.Exr,
                        src_item.Prdis,
                        src_item.Dis,
                        src_item.Adis,
                        src_item.Vra,
                        src_item.Vam,
                        Odt = SafeString(src_item.Odt, 255),
                        src_item.Odr,
                        src_item.Odam,
                        Olt = SafeString(src_item.Olt, 255),
                        src_item.Olr,
                        src_item.Olam,
                        src_item.Consfee,
                        src_item.Spro,
                        src_item.Bros,
                        src_item.Tcpbs,
                        src_item.Cop,
                        src_item.Vop,
                        Bsrn = SafeString(src_item.Bsrn, 12),
                        src_item.Tsstam,
                        src_item.Nw,
                        src_item.Ssrv,
                        src_item.Sscv,
                        IDD = IDD_OF_TAXDTL,
                        UID = SafeString(src_item.UID, 100),
                        RefrenceNumber = SafeString(src_item.RefrenceNumber, 100),
                        TheStatus = status,
                        ApiTypeSent = _apitypesent,
                        SentTaxMemory = SafeString(MemoryID, 12),
                        NUMBER,
                        TAG,
                        DATE_N = L_DRV_TBL_US.First().DATE_N
                    };


                    dbms.DoExecuteSQL(insertSql, p);
                }
            }

            void RecordUnknownSend(byte apiType, Exception sendEx)
            {
                try
                {
                    InsertTaxRows("UNKNOWN", apiType);
                }
                catch (Exception dbEx)
                {
                    CL_Generaly.DoGetwriteAppenLog($"UNKNOWN rows not saved for invoice {NUMBER}: {dbEx}");
                    MoadianRules.WriteRecoveryFile(new
                    {
                        SavedAt = DateTime.Now,
                        Reason = "ارسال تکی: پاسخ سامانه نرسید و ثبت UNKNOWN در دیتابیس هم ناموفق بود",
                        Taxid = L_TAXDTL_US.FirstOrDefault()?.Taxid,
                        Inno = L_TAXDTL_US.FirstOrDefault()?.Inno,
                        NUMBER,
                        TAG,
                        ApiTypeSent = apiType,
                        SendError = sendEx.Message,
                        DbError = dbEx.Message
                    });
                }
            }
            }
            finally
            {
                taxService?.Dispose();
            }
        }


    }
}
