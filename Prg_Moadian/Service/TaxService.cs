using Newtonsoft.Json;
using TaxCollectData.Library.Business;
using TaxCollectData.Library.Dto.Config;
using TaxCollectData.Library.Dto.Content;
using TaxCollectData.Library.Dto.Properties;
using TaxCollectData.Library.Dto.Transfer;
using TaxCollectData.Library.Dto;
using TaxCollectData.Library.Enums;
using Prg_Moadian.CNNMANAGER;
using static Prg_Moadian.Generaly.CL_Generaly;

namespace Prg_Moadian.Service
{
    public class TaxService
    {
        private static readonly object _initLock = new object();

        public TaxService(string MemoryId, string PrivateKey, string TaxUrl)
        {
            lock (_initLock)
            {
                try
                {
                    TaxApiService.Instance.Init(MemoryId, new SignatoryConfig(PrivateKey, null), new NormalProperties(ClientType.SELF_TSP), TaxUrl);
                    ServerInformationModel serverInformation = TaxApiService.Instance.TaxApis.GetServerInformation();

                    if (serverInformation != null)
                    {
                        var serverTimeMs = serverInformation.ServerTime;
                        if (serverTimeMs > 0)
                        {
                            var serverUtc = DateTimeOffset.FromUnixTimeMilliseconds(serverTimeMs).UtcDateTime;
                            var skew = serverUtc - DateTime.UtcNow;
                            if (Math.Abs(skew.TotalHours) < 12)
                            {
                                TimeSync.SyncWithServer(serverTimeMs);
                                TokenLifeTime.ServerUtcTime = serverUtc;
                                TokenLifeTime.ServerClockSkew = skew;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    // دور زدن محدودیت internal بودن کلاس خطا
                    if (ex.GetType().Name == "TaxApiException")
                    {
                        throw new Exception("خطا در دریافت اطلاعات سرور مودیان. احتمالاً سامانه در دسترس نیست یا قطع می‌باشد.");
                    }

                    throw new Exception($"خطای ناشناخته در ارتباط اولیه: {ex.Message}");
                }
            }
        }

        public TaxModel.RequestTokenModel RequestToken()
        {
            try
            {
                TokenModel tokenModel = TaxApiService.Instance.TaxApis.RequestToken();

                if (tokenModel == null || string.IsNullOrEmpty(tokenModel.Token))
                {
                    throw new Exception("پاسخ دریافتی از سامانه مودیان خالی است.");
                }

                var TMRT = new TaxModel.RequestTokenModel();
                if (tokenModel.ExpiresIn != null)
                {
                    TMRT.ExpireIn = tokenModel.ExpiresIn;
                }
                TMRT.Token = tokenModel.Token;
                return TMRT;
            }
            catch (Exception ex)
            {
                // دور زدن محدودیت internal
                if (ex.GetType().Name == "TaxApiException")
                {
                    // پیام کاملاً کاربردی و قابل فهم برای مشتری
                    string userFriendlyMessage =
                        "ارتباط نرم‌افزار با سامانه مودیان برقرار نشد (خطای احراز هویت).\n\n" +
                        "دلیل: شناسه حافظه مالیاتی (۶ کاراکتری) یا فایل کلید ثبت شده در نرم‌افزار نامعتبر است.\n\n" +
                        "راه حل: لطفاً وارد کارپوشه مالیاتی خود (my.tax.gov.ir) شوید، در بخش عضویت، " +
                        "یک «شناسه یکتای حافظه مالیاتی جدید» دریافت کنید و آن را در تنظیمات نرم‌افزار جایگزین نمایید.";

                    throw new Exception(userFriendlyMessage);
                }

                throw new Exception($"خطا در اتصال به سامانه مودیان: {ex.Message}");
            }
        }

        public string RequestTaxId(string memoryId, DateTime date)
        {
            // بازه [1, 999_999_999] — serial=0 نامعتبر است، 999_999_999 حداکثر مجاز مودیان
            //
            // این رفتار عمدی است: کامیت d968e70 آن را برای رفع خطای 0300101 پس از ابطالی
            // گذاشت («Taxid قبلاً از Inno ثابت ساخته می‌شد … سامانه همان Taxid را رد می‌کرد»).
            // تلاش برای ساختن سریال از روی Inno قبلاً چند بار امتحان و برگردانده شده است.
            long serial = Random.Shared.Next(1, 1_000_000_000);
            return TaxApiService.Instance.TaxIdGenerator.GenerateTaxId(memoryId, serial, date);
        }

        public static long ConvertDateToLong(DateTime dateTime)
        {
            var iranOffset = new TimeSpan(3, 30, 0);
            // اگر Kind=Utc بود ابتدا با آفست ثابت ایران تبدیل کن (ایران DST ندارد)
            if (dateTime.Kind == DateTimeKind.Utc)
                dateTime = dateTime + iranOffset;
            return new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified), iranOffset).ToUnixTimeMilliseconds();
        }

        /// <summary>
        /// عددِ اعشاری بی صفرِ انتهایی (6450000.00000000 → 6450000، 0.00 → 0). SDK امضای بسته را از متنِ همین عدد می‌سازد و سامانه
        /// صفرِ انتهایی را حساب نمی‌کند؛ ارسالِ مجدد و پنجره‌ی اصلاحی اقلام را از TAXDTL می‌خوانند و مقیاسِ ستون (Fee decimal(18,8)،
        /// Vra decimal(4,2)، …) می‌ماند، چون setter ِ TAXDTL مقدارِ برابر را عوض نمی‌کند. سامانه‌ی آزمایشیِ واقعی هر دو را با 4212
        /// «امضا بسته صحیح نمی باشد» رد کرد (۱۴۰۵/۰۹/۱۲، از سفیر). همان NormalizeDecimal ِ نسخه‌ی سفیر؛ عددِ اعشاریِ واقعی (536.3) همان می‌ماند.
        /// همه‌ی فیلدهای اعشاری با این می‌روند (پنجره‌ی اصلاحی تخفیفِ تایپ‌شده‌ی «1000.00» را هم نگه می‌دارد) و ارسال گروهی Am را.
        /// </summary>
        internal static decimal NormalizeDecimal(decimal value)
            => value == 0m ? 0m
             : decimal.Parse(value.ToString("0.############################", System.Globalization.CultureInfo.InvariantCulture),
                             System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// ارسالِ صورتحساب با فرهنگِ Invariant. SDK متنِ امضا را با ToString() ِ فرهنگِ جاری می‌سازد (Newtonsoft JValue)، ولی
        /// بدنه‌ی JSON همیشه «.» دارد؛ با فرهنگِ fa-IR ِ بی‌تغییر جداکننده «٫» است و 536.3 با «536٫3» امضا می‌شد (4212).
        /// جایی که جداکننده همان «.» است فرقی نمی‌کند.
        /// </summary>
        public static T WithInvariantCulture<T>(Func<T> send)
        {
            var saved = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            try { return send(); }
            finally { System.Globalization.CultureInfo.CurrentCulture = saved; }
        }

        /// <param name="uid">
        /// اگر داده شود، بسته با همین uid می‌رود (SendTspInvoices با FiscalId خالی — همان
        /// بستهٔ SendInvoices، فقط uid از ما؛ همان راهی که ارسال گروهی از ۱۴۰۵/۰۷/۲۲ می‌رود).
        /// فایده‌اش: اگر پاسخ نرسید، uid را از قبل داریم و می‌شود با InquiryByUidAndFiscalId
        /// پرسید. null = رفتار قدیمی (uid را SDK می‌سازد).
        /// </param>
        public TaxModel.SendInvoicesModel SendInvoices(TaxModel.InvoiceModel.Header header, List<TaxModel.InvoiceModel.Body> body, List<TaxModel.InvoiceModel.Payment> payment, string? uid = null)
        {
            List<InvoiceDto> list = new List<InvoiceDto>();
            List<InvoiceBodyDto> list2 = new List<InvoiceBodyDto>();
            List<PaymentDto> list3 = new List<PaymentDto>();
            List<InvoiceExtension> list4 = new List<InvoiceExtension>();
            InvoiceHeaderDto header2 = new InvoiceHeaderDto
            {
                Bbc = ((header.Bbc == string.Empty) ? null : header.Bbc),
                Bid = ((header.Bid == string.Empty) ? null : header.Bid),
                Billid = ((header.Billid == string.Empty) ? null : header.Billid),
                Bpc = ((header.Bpc == string.Empty) ? null : header.Bpc),
                Bpn = ((header.Bpn == string.Empty) ? null : header.Bpn),
                Cap = NormalizeDecimal(header.Cap),
                Cdcd = ((header.Cdcd == 0) ? null : new int?(header.Cdcd)),
                Cdcn = ((header.Cdcn == string.Empty) ? null : header.Cdcn),
                Crn = ((header.Crn == string.Empty) ? null : header.Crn),
                Ft = ((header.Ft == 0) ? null : new int?(header.Ft)),
                Indati2m = header.Indati2m,
                Indatim = header.Indatim,
                Inno = ((header.Inno == string.Empty) ? null : header.Inno),
                Inp = header.Inp,
                Ins = header.Ins,
                Insr = header.Insr, // قاعده ارسال (ماده ۹) — جدول ۸۶ ص۹۳ V7.9
                Insp = NormalizeDecimal(header.Insp),
                Inty = header.Inty,
                Irtaxid = ((header.Irtaxid == string.Empty) ? null : header.Irtaxid),
                Sbc = ((header.Sbc == string.Empty) ? null : header.Sbc),
                Scc = ((header.Scc == string.Empty) ? null : header.Scc),
                Scln = ((header.Scln == string.Empty) ? null : header.Scln),
                Setm = header.Setm,
                Tadis = NormalizeDecimal(header.Tadis),
                Tax17 = NormalizeDecimal(header.Tax17),
                Taxid = ((header.Taxid == string.Empty) ? null : header.Taxid),
                Tbill = NormalizeDecimal(header.Tbill),
                Tdis = NormalizeDecimal(header.Tdis),
                Tinb = ((header.Tinb == string.Empty) ? null : header.Tinb),
                Tins = ((header.Tins == string.Empty) ? null : header.Tins),
                Tob = header.Tob,
                Tocv = ((header.Tocv == 0m) ? null : new decimal?(NormalizeDecimal(header.Tocv))),
                Todam = NormalizeDecimal(header.Todam),
                Tonw = ((header.Tonw == 0m) ? null : new decimal?(NormalizeDecimal(header.Tonw))),
                Torv = ((header.Torv == 0m) ? null : new decimal?(NormalizeDecimal(header.Torv))),
                Tprdis = NormalizeDecimal(header.Tprdis),
                Tvam = NormalizeDecimal(header.Tvam),
                Tvop = NormalizeDecimal(header.Tvop)
            };
            foreach (TaxModel.InvoiceModel.Body item in body)
            {
                list2.Add(new InvoiceBodyDto
                {
                    Adis = NormalizeDecimal(item.Adis),
                    Am = NormalizeDecimal(item.Am),
                    Bros = NormalizeDecimal(item.Bros),
                    Bsrn = ((item.Bsrn == string.Empty) ? null : item.Bsrn),
                    Cfee = ((item.Cfee == 0m) ? null : new decimal?(NormalizeDecimal(item.Cfee))),
                    Consfee = NormalizeDecimal(item.Consfee),
                    Cop = NormalizeDecimal(item.Cop),
                    Cut = ((item.Cut == string.Empty) ? null : item.Cut),
                    Dis = NormalizeDecimal(item.Dis),
                    Exr = ((item.Exr == 0m) ? null : new decimal?(NormalizeDecimal(item.Exr))),
                    Fee = NormalizeDecimal(item.Fee),
                    Mu = ((item.Mu == string.Empty) ? null : item.Mu),
                    Nw = ((item.Nw == 0m) ? null : new decimal?(NormalizeDecimal(item.Nw))),
                    Odam = NormalizeDecimal(item.Odam),
                    Odr = NormalizeDecimal(item.Odr),
                    Odt = ((item.Odt == string.Empty) ? null : item.Odt),
                    Olam = NormalizeDecimal(item.Olam),
                    Olr = NormalizeDecimal(item.Olr),
                    Olt = ((item.Olt == string.Empty) ? null : item.Olt),
                    Prdis = NormalizeDecimal(item.Prdis),
                    Spro = NormalizeDecimal(item.Spro),
                    Sscv = ((item.Sscv == 0m) ? null : new decimal?(NormalizeDecimal(item.Sscv))),
                    Ssrv = ((item.Ssrv == 0m) ? null : new decimal?(NormalizeDecimal(item.Ssrv))),
                    Sstid = ((item.Sstid == string.Empty) ? null : item.Sstid),
                    Sstt = ((item.Sstt == string.Empty) ? null : item.Sstt),
                    Tcpbs = NormalizeDecimal(item.Tcpbs),
                    Tsstam = NormalizeDecimal(item.Tsstam),
                    Vam = NormalizeDecimal(item.Vam),
                    Vop = NormalizeDecimal(item.Vop),
                    Vra = NormalizeDecimal(item.Vra)
                });
            }

            foreach (TaxModel.InvoiceModel.Payment item2 in payment)
            {
                list3.Add(new PaymentDto
                {
                    Acn = item2.Acn,
                    Iinn = item2.Iinn,
                    Pcn = item2.Pcn,
                    Pdt = item2.Pdt,
                    Pid = item2.Pid,
                    Pmt = item2.Pmt,
                    Pv = item2.Pv,
                    Trmn = item2.Trmn,
                    Trn = item2.Trn
                });
            }

            list4.Add(new InvoiceExtension());
            list.Add(new InvoiceDto
            {
                Header = header2,
                Body = list2,
                Payments = list3,
                Extension = list4
            });

            TaxModel.SendInvoicesModel sendInvoicesModel = new TaxModel.SendInvoicesModel();
            HttpResponse<AsyncResponseModel> httpResponse = WithInvariantCulture(() => string.IsNullOrWhiteSpace(uid)
                ? TaxApiService.Instance.TaxApis.SendInvoices(list, null)
                : TaxApiService.Instance.TaxApis.SendTspInvoices(
                    list.Select(dto => new InvoiceDtoWrapper { Invoice = dto, Uid = uid }).ToList(), null));
            const string serverSideErrorMessage = "خطا در ارتباط با سامانه مودیان رخ داد و مشکل از سمت سرورهای سامانه است. لطفاً بعداً دوباره تلاش کنید.";
            HashSet<PacketResponse>? packetResponses = httpResponse.Body?.Result;
            if (packetResponses == null || !packetResponses.Any())
            {
                List<ErrorModel>? responseErrors = httpResponse.Body?.Errors;
                List<string>? errorMessages = responseErrors?
                    .Where(error => error != null && (!string.IsNullOrWhiteSpace(error.ErrorCode) || !string.IsNullOrWhiteSpace(error.Detail)))
                    .Select(error => $"{error?.ErrorCode}: {error?.Detail}")
                    .Where(message => !string.IsNullOrWhiteSpace(message))
                    .ToList();

                if (errorMessages != null && errorMessages.Count > 0)
                    throw new InvalidOperationException($"{serverSideErrorMessage} جزئیات: {string.Join(" | ", errorMessages)}");

                // نه نتیجه‌ای آمد نه خطای مشخصی: نمی‌دانیم سامانه صورتحساب را گرفته یا نه.
                throw new MoadianOutcomeUnknownException($"{serverSideErrorMessage} جزئیات: Status Code : {httpResponse.Status}");
            }

            // با uid جفت کن، نه با ترتیب؛ یک بسته است ولی همان قاعدهٔ گروهی.
            PacketResponse? packetResponse = string.IsNullOrWhiteSpace(uid)
                ? packetResponses.FirstOrDefault()
                : packetResponses.FirstOrDefault(p => p != null && string.Equals(p.Uid, uid, StringComparison.OrdinalIgnoreCase))
                  ?? packetResponses.FirstOrDefault();

            if (packetResponse == null)
            {
                throw new InvalidOperationException($"{serverSideErrorMessage} جزئیات: پاسخ دریافتی از سرور نامعتبر بود.");
            }

            sendInvoicesModel.ReferenceNumber = packetResponse.ReferenceNumber;
            sendInvoicesModel.Uid = packetResponse.Uid;
            sendInvoicesModel.TaxId = header.Taxid;
            return sendInvoicesModel;

        }

        public TaxModel.InquiryByReferenceIdModel.Root InquiryByReferenceId(string referenceCode)
        {
            List<string> list = new List<string>();
            list.Add(referenceCode);
            List<InquiryResultModel> list2 = TaxApiService.Instance.TaxApis.InquiryByReferenceId(list);
            TaxModel.InquiryByReferenceIdModel inquiryByReferenceIdModel = new TaxModel.InquiryByReferenceIdModel();
            if (list2 == null || !list2.Any())
            {
                return null;
            }
            string value = list2.Select((InquiryResultModel x) => x.Data).FirstOrDefault()!.ToString();
            TaxModel.InquiryByReferenceIdModel.Root root = JsonConvert.DeserializeObject<TaxModel.InquiryByReferenceIdModel.Root>(value);
            root.status = list2[0].Status;
            return root;
        }

        ////public string RequestTaxIdWithSpecificSerial(string memoryId, DateTime date, long serial)
        ////{
        ////    //این به خاطر حالتی که کاربر یه فاکتور رو ارسال میکنه > بعد اون رو ابطال میکنه > بعد همون رو میاد دوباره ارسال کنه > به خطای 300101	مقدار فیلد «شماره مالیاتی صورتحساب» با اطلاعات سامانه منطبق نیست. میخوره > بنا بر این کلا کامنت شده
        ////    // اینجا دیگه رندوم نیست، دقیقاً سریالی که می‌خواهیم را می‌فرستیم
        ////    return TaxApiService.Instance.TaxIdGenerator.GenerateTaxId(memoryId, serial, date);
        ////}

    }

    /// <summary>
    /// سامانه پاسخ داد ولی نه نتیجه‌ای داشت نه خطای مشخصی. سرنوشت صورتحساب نامعلوم است.
    /// از InvalidOperationException ارث می‌برد تا هیچ catch موجودی عوض نشود.
    /// </summary>
    public class MoadianOutcomeUnknownException : InvalidOperationException
    {
        public MoadianOutcomeUnknownException(string message) : base(message) { }
    }
}
