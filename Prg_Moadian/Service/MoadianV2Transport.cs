using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Prg_Moadian.CNNMANAGER;
using TaxCollectData.Library.Dto;
using TaxCollectData.Library.Dto.Content;
using TaxCollectData.Library.Dto.Transfer;
using static Prg_Moadian.Generaly.CL_Generaly;

namespace Prg_Moadian.Service
{
    /// <summary>
    /// اتصال مستقیم به وب سرویس نسخه ۲ سامانه مودیان (احراز هویت JWS با گواهی امضای X.509 و رمزنگاری JWE)
    /// بدون تغییر بسته TaxCollectData.Library 0.0.34 که برای حالت پیش فرض نسخه ۱ دست نخورده می ماند.
    /// </summary>
    public sealed class MoadianV2Transport : IDisposable
    {
        public const string MainV2Url = "https://tp.tax.gov.ir/requestsmanager/api/v2/";
        public const string SandboxV2Url = "https://sandboxrc.tax.gov.ir/requestsmanager/api/v2/";

        private static readonly JsonSerializerOptions InvoiceJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false
        };

        private static readonly JsonSerializerOptions CamelJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        private static readonly int[,] VerhoeffD =
        {
            {0,1,2,3,4,5,6,7,8,9},{1,2,3,4,0,6,7,8,9,5},{2,3,4,0,1,7,8,9,5,6},{3,4,0,1,2,8,9,5,6,7},
            {4,0,1,2,3,9,5,6,7,8},{5,9,8,7,6,0,4,3,2,1},{6,5,9,8,7,1,0,4,3,2},{7,6,5,9,8,2,1,0,4,3},
            {8,7,6,5,9,3,2,1,0,4},{9,8,7,6,5,4,3,2,1,0}
        };

        private static readonly int[,] VerhoeffP =
        {
            {0,1,2,3,4,5,6,7,8,9},{1,5,7,6,2,8,3,0,9,4},{5,8,0,3,7,9,6,1,4,2},{8,9,1,6,0,4,3,5,2,7},
            {9,4,5,3,1,2,6,8,7,0},{4,2,8,6,5,7,3,9,0,1},{2,7,9,3,8,0,6,4,1,5},{7,0,4,6,9,1,3,2,5,8}
        };

        private static readonly int[] VerhoeffInv = { 0, 4, 3, 2, 1, 5, 6, 7, 8, 9 };

        private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        private readonly string _memoryId;
        private readonly RSA _privateKey;
        private readonly X509Certificate2 _certificate;
        private readonly string _baseUrl;
        private readonly HttpClient _http;
        private RSA? _serverPublicKey;
        private string? _serverKeyId;

        public MoadianV2Transport(string memoryId, string privateKeyRaw, string? certificateRaw, string taxUrl, HttpClient? httpClient = null)
        {
            if (string.IsNullOrWhiteSpace(memoryId))
                throw new InvalidOperationException("شناسه یکتای حافظه مالیاتی در تنظیمات سیستم ثبت نشده است.");

            _memoryId = memoryId.Trim();
            _baseUrl = ToV2BaseUrl(taxUrl);
            _privateKey = LoadPrivateKey(privateKeyRaw);
            try
            {
                _certificate = LoadCertificate(certificateRaw);
                EnsureKeyMatchesCertificate(_privateKey, _certificate);
            }
            catch
            {
                _privateKey.Dispose();
                throw;
            }

            _http = httpClient ?? SharedHttp;
        }

        public string BaseUrl => _baseUrl;

        public static bool ReadUseV2(CL_CCNNMANAGER? db)
        {
            if (db == null) return false;
            try
            {
                var v = db.DoGetDataSQL<int>(@"
                    SELECT CASE
                             WHEN OBJECT_ID('dbo.SAZMAN', 'U') IS NULL OR COL_LENGTH('dbo.SAZMAN', 'MOADIAN_USE_V2') IS NULL THEN 0
                             ELSE ISNULL((SELECT TOP 1 CAST(MOADIAN_USE_V2 AS int) FROM dbo.SAZMAN), 0)
                           END").FirstOrDefault();
                return v != 0;
            }
            catch
            {
                return false;
            }
        }

        public static string? ReadCertificate(CL_CCNNMANAGER? db)
        {
            if (db == null) return null;
            try
            {
                var raw = db.DoGetDataSQL<string?>(@"
                    SELECT CASE
                             WHEN OBJECT_ID('dbo.SAZMAN', 'U') IS NULL OR COL_LENGTH('dbo.SAZMAN', 'Dcertificate') IS NULL THEN CAST(NULL AS nvarchar(max))
                             ELSE (SELECT TOP 1 CAST(Dcertificate AS nvarchar(max)) FROM dbo.SAZMAN)
                           END").FirstOrDefault();
                var trimmed = raw?.Trim();
                return string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, "Checked", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : trimmed;
            }
            catch
            {
                return null;
            }
        }

        public static string ToV2BaseUrl(string? taxUrl)
        {
            var raw = (taxUrl ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw)) return MainV2Url;
            if (raw.Contains("tp.tax.gov.ir", StringComparison.OrdinalIgnoreCase) && raw.Contains("/req/api", StringComparison.OrdinalIgnoreCase))
                return MainV2Url;
            if (raw.Contains("sandboxrc.tax.gov.ir", StringComparison.OrdinalIgnoreCase) && raw.Contains("/req/api", StringComparison.OrdinalIgnoreCase))
                return SandboxV2Url;

            var idx = raw.IndexOf("/req/api", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var root = raw[..idx].TrimEnd('/');
                return $"{root}/requestsmanager/api/v2/";
            }
            return raw.TrimEnd('/') + "/";
        }

        public static RSA LoadPrivateKey(string? keyRaw)
        {
            var s = keyRaw?.Trim();
            if (string.IsNullOrEmpty(s) || string.Equals(s, "Checked", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("کلید خصوصی سامانه مودیان در تنظیمات سیستم ثبت نشده است.");

            var rsa = RSA.Create();
            try
            {
                if (s.Contains("-----BEGIN", StringComparison.OrdinalIgnoreCase))
                {
                    rsa.ImportFromPem(s);
                    return rsa;
                }
                var body = StripPemMarkers(s, "PRIVATE KEY", "RSA PRIVATE KEY");
                var bytes = Convert.FromBase64String(body);
                try
                {
                    rsa.ImportPkcs8PrivateKey(bytes, out _);
                }
                catch
                {
                    rsa.ImportRSAPrivateKey(bytes, out _);
                }
                return rsa;
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                rsa.Dispose();
                throw new InvalidOperationException("کلید خصوصی سامانه مودیان خوانده نشد؛ فرمت کلید را در تنظیمات سیستم بررسی کنید.", ex);
            }
        }

        public static X509Certificate2 LoadCertificate(string? certRaw)
        {
            var s = certRaw?.Trim();
            if (string.IsNullOrEmpty(s) || string.Equals(s, "Checked", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "حالت اتصال روی «نسخه ۲ (با گواهی امضا)» است اما گواهی امضای دیجیتال در تنظیمات سیستم ثبت نشده است. متن گواهی را ثبت کنید یا حالت اتصال را به «نسخه ۱ (بدون گواهی امضا)» برگردانید.");

            try
            {
                var body = ExtractFirstCertificateBase64(s);
                var bytes = Convert.FromBase64String(body);
                return new X509Certificate2(bytes);
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                throw new InvalidOperationException(
                    "گواهی امضای دیجیتال ثبت‌شده (Dcertificate) معتبر نیست؛ متن کامل فایل گواهی (crt یا cer) را در تنظیمات سیستم دوباره ذخیره کنید.", ex);
            }
        }

        private static string ExtractFirstCertificateBase64(string raw)
        {
            const string begin = "-----BEGIN CERTIFICATE-----";
            const string end = "-----END CERTIFICATE-----";
            var b = raw.IndexOf(begin, StringComparison.OrdinalIgnoreCase);
            if (b >= 0)
            {
                var start = b + begin.Length;
                var e = raw.IndexOf(end, start, StringComparison.OrdinalIgnoreCase);
                if (e > start)
                    return new string(raw[start..e].Where(c => !char.IsWhiteSpace(c)).ToArray());
            }
            return StripPemMarkers(raw, "CERTIFICATE");
        }

        public static bool PublicKeysMatch(RSA privateKey, X509Certificate2 certificate)
        {
            using var certRsa = certificate.GetRSAPublicKey();
            if (certRsa == null) return false;
            var p1 = privateKey.ExportParameters(false);
            var p2 = certRsa.ExportParameters(false);
            return p1.Modulus != null && p2.Modulus != null && p1.Modulus.AsSpan().SequenceEqual(p2.Modulus)
                && p1.Exponent != null && p2.Exponent != null && p1.Exponent.AsSpan().SequenceEqual(p2.Exponent);
        }

        private static void EnsureKeyMatchesCertificate(RSA privateKey, X509Certificate2 certificate)
        {
            if (!PublicKeysMatch(privateKey, certificate))
                throw new InvalidOperationException("کلید خصوصی ثبت‌شده با گواهی امضای دیجیتال مطابقت ندارد.");
        }

        /// <summary>تولید شماره مالیاتی ۲۲ کاراکتری مطابق الگوریتم SDK 2.0.32.</summary>
        public static string GenerateTaxId(string clientId, long serial, DateTime date)
        {
            if (string.IsNullOrWhiteSpace(clientId))
                throw new ArgumentException("ClientId cannot be null or empty", nameof(clientId));
            if (serial < 0)
                throw new ArgumentException("Serial cannot be negative", nameof(serial));

            var timeDayRange = (int)(new DateTimeOffset(date).ToUnixTimeSeconds() / (3600 * 24));
            var hexTime = Convert.ToString(timeDayRange, 16).PadLeft(5, '0');
            var hexSerial = Convert.ToString(serial, 16).PadLeft(10, '0');

            var dec = new StringBuilder();
            foreach (var ch in clientId.Trim())
                dec.Append(char.IsDigit(ch) ? ch.ToString() : ((int)ch).ToString());
            dec.Append(timeDayRange.ToString().PadLeft(6, '0'));
            dec.Append(serial.ToString().PadLeft(12, '0'));

            var checkDigit = VerhoeffCheckDigit(dec.ToString());
            return $"{clientId.Trim()}{hexTime}{hexSerial}{checkDigit}".ToUpperInvariant();
        }

        private static string VerhoeffCheckDigit(string digits)
        {
            var c = 0;
            for (var i = 0; i < digits.Length; i++)
            {
                var d = digits[digits.Length - 1 - i] - '0';
                c = VerhoeffD[c, VerhoeffP[(i + 1) % 8, d]];
            }
            return VerhoeffInv[c].ToString();
        }

        public string SignJws(string payloadJson, DateTimeOffset? utcNow = null)
        {
            var effectiveUtc = utcNow ?? DateTimeOffset.UtcNow.Add(
                Math.Abs(TimeSync.TimeOffset.TotalHours) < 12 ? TimeSync.TimeOffset : TimeSpan.Zero);
            var sigT = effectiveUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            var headerJson = JsonSerializer.SerializeToUtf8Bytes(new
            {
                alg = "RS256",
                typ = "jose",
                sigT,
                x5c = new[] { Convert.ToBase64String(_certificate.RawData) },
                crit = new[] { "sigT" },
                cty = "text/plain"
            }, CamelJsonOptions);

            var payloadBytes = Encoding.UTF8.GetBytes(payloadJson);
            var signingInput = $"{Base64UrlEncode(headerJson)}.{Base64UrlEncode(payloadBytes)}";
            var sig = _privateKey.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return $"{signingInput}.{Base64UrlEncode(sig)}";
        }

        public static string EncryptJwe(string plaintextJws, RSA serverPublicKey, string keyId)
        {
            var headerBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                alg = "RSA-OAEP-256",
                enc = "A256GCM",
                kid = keyId
            }, CamelJsonOptions);
            var protectedHeader = Base64UrlEncode(headerBytes);

            var cek = RandomNumberGenerator.GetBytes(32);
            var iv = RandomNumberGenerator.GetBytes(12);
            var encryptedKey = serverPublicKey.Encrypt(cek, RSAEncryptionPadding.OaepSHA256);

            var plainBytes = Encoding.UTF8.GetBytes(plaintextJws);
            var cipherBytes = new byte[plainBytes.Length];
            var tag = new byte[16];
            var aad = Encoding.ASCII.GetBytes(protectedHeader);

            using (var aes = new AesGcm(cek))
                aes.Encrypt(iv, plainBytes, cipherBytes, tag, aad);

            return $"{protectedHeader}.{Base64UrlEncode(encryptedKey)}.{Base64UrlEncode(iv)}.{Base64UrlEncode(cipherBytes)}.{Base64UrlEncode(tag)}";
        }

        public ServerInformationModel GetServerInformation()
        {
            var token = CreateAuthToken();
            var (status, body) = SendSync(HttpMethod.Get, "server-information", token, content: null);
            if (status < 200 || status >= 300)
                throw new InvalidOperationException(FormatV2Error(status, body, "خطا در دریافت اطلاعات سرور نسخه ۲ سامانه مودیان."));

            V2ServerInfoPayload? dto;
            try
            {
                dto = JsonSerializer.Deserialize<V2ServerInfoPayload>(body, CamelJsonOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException("پاسخ اطلاعات سرور نسخه ۲ معتبر (JSON) نبود.", ex);
            }
            if (dto == null)
                throw new InvalidOperationException("پاسخ اطلاعات سرور نسخه ۲ خالی بود.");

            if (dto.ServerTime > 0)
            {
                var serverUtc = DateTimeOffset.FromUnixTimeMilliseconds(dto.ServerTime).UtcDateTime;
                var skew = serverUtc - DateTime.UtcNow;
                if (Math.Abs(skew.TotalHours) < 12)
                {
                    TimeSync.SyncWithServer(dto.ServerTime);
                    TokenLifeTime.ServerUtcTime = serverUtc;
                    TokenLifeTime.ServerClockSkew = skew;
                }
            }

            var selected = dto.PublicKeys?.FirstOrDefault(k => k.Purpose == 1 && !string.IsNullOrWhiteSpace(k.Key))
                        ?? dto.PublicKeys?.FirstOrDefault(k => !string.IsNullOrWhiteSpace(k.Key));

            var publicKeys = new List<KeyDto>();
            if (dto.PublicKeys != null)
            {
                foreach (var pk in dto.PublicKeys)
                {
                    publicKeys.Add(new KeyDto(
                        pk.Key ?? string.Empty,
                        pk.Id ?? string.Empty,
                        pk.Algorithm ?? string.Empty,
                        pk.Purpose ?? 0));
                }
            }

            if (selected != null && !string.IsNullOrWhiteSpace(selected.Key))
            {
                _serverPublicKey?.Dispose();
                _serverPublicKey = LoadPublicKey(selected.Key);
                _serverKeyId = selected.Id ?? string.Empty;
            }

            return new ServerInformationModel(dto.ServerTime, publicKeys);
        }

        public HttpResponse<AsyncResponseModel> SendInvoiceBatch(IReadOnlyList<(InvoiceDto Invoice, string Uid)> items)
        {
            if (items == null || items.Count == 0)
                throw new ArgumentException("فهرست صورتحساب ها خالی است.", nameof(items));

            if (_serverPublicKey == null || string.IsNullOrEmpty(_serverKeyId))
                GetServerInformation();

            if (_serverPublicKey == null || string.IsNullOrEmpty(_serverKeyId))
                throw new InvalidOperationException("کلید رمزنگاری سرور مودیان (نسخه ۲) دریافت نشد.");

            var packets = new List<object>(items.Count);
            foreach (var (invoice, uid) in items)
            {
                var invoiceJson = SerializeInvoiceForV2(invoice);
                var jws = SignJws(invoiceJson);
                var jwe = EncryptJwe(jws, _serverPublicKey, _serverKeyId);
                packets.Add(new
                {
                    payload = jwe,
                    header = new
                    {
                        requestTraceId = string.IsNullOrWhiteSpace(uid) ? Guid.NewGuid().ToString() : uid,
                        fiscalId = _memoryId
                    }
                });
            }

            var reqJson = JsonSerializer.Serialize(packets, CamelJsonOptions);
            using var content = new StringContent(reqJson, Encoding.UTF8, "application/json");
            var token = CreateAuthToken();
            var (status, body) = SendSync(HttpMethod.Post, "invoice", token, content);

            if (status >= 200 && status < 300)
            {
                V2BatchResponsePayload? parsed = null;
                if (!string.IsNullOrWhiteSpace(body))
                {
                    try { parsed = JsonSerializer.Deserialize<V2BatchResponsePayload>(body, CamelJsonOptions); }
                    catch (JsonException) { parsed = null; }
                }
                var resultSet = new HashSet<PacketResponse>();
                if (parsed?.Result != null)
                {
                    foreach (var p in parsed.Result)
                    {
                        var errDetail = string.Empty;
                        if (string.IsNullOrWhiteSpace(p.ReferenceNumber)
                            && p.Data is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } d)
                        {
                            errDetail = d.ValueKind == JsonValueKind.String ? (d.GetString() ?? string.Empty) : d.GetRawText();
                        }
                        resultSet.Add(new PacketResponse(p.Uid ?? string.Empty, p.ReferenceNumber ?? string.Empty, string.Empty, errDetail));
                    }
                }
                var errors = ParseErrorModels(body);
                return new HttpResponse<AsyncResponseModel>(new AsyncResponseModel(parsed?.Timestamp ?? 0, resultSet, errors), status);
            }

            var errModels = ParseErrorModels(body);
            // برای کدهای 5xx یا خطای بدون بدنه JSON (مثلا تایم‌اوت HTML دروازه)، errModels را خالی بگذار تا سرنوشت بسته نامعلوم (UNKNOWN) ثبت شود و ارسال تکراری صورتحساب رخ ندهد.
            if (errModels.Count == 0 && status >= 400 && status < 500)
                errModels.Add(new ErrorModel(FormatV2Error(status, body, $"خطای سرور مودیان نسخه ۲ (کد HTTP {status})."), $"HTTP_{status}"));

            return new HttpResponse<AsyncResponseModel>(new AsyncResponseModel(0, new HashSet<PacketResponse>(), errModels), status);
        }

        public List<InquiryResultModel> InquiryByReferenceIds(IEnumerable<string> referenceIds)
        {
            var refs = referenceIds?.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct().ToList()
                       ?? new List<string>();
            if (refs.Count == 0) return new List<InquiryResultModel>();

            var query = string.Join("&", refs.Select(r => "referenceIds=" + Uri.EscapeDataString(r)));
            var token = CreateAuthToken();
            var (status, body) = SendSync(HttpMethod.Get, $"inquiry-by-reference-id?{query}", token, content: null);
            if (status < 200 || status >= 300)
                throw new InvalidOperationException(FormatV2Error(status, body, $"خطا در استعلام نسخه ۲ سامانه مودیان (کد HTTP {status})."));

            return ParseInquiryResults(body);
        }

        public List<InquiryResultModel> InquiryByUids(IEnumerable<string> uids)
        {
            var list = uids?.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()).Distinct().ToList()
                       ?? new List<string>();
            if (list.Count == 0) return new List<InquiryResultModel>();

            var query = $"fiscalId={Uri.EscapeDataString(_memoryId)}&" +
                        string.Join("&", list.Select(u => "uidList=" + Uri.EscapeDataString(u)));
            var token = CreateAuthToken();
            var (status, body) = SendSync(HttpMethod.Get, $"inquiry-by-uid?{query}", token, content: null);
            if (status < 200 || status >= 300)
                throw new InvalidOperationException(FormatV2Error(status, body, $"خطا در استعلام با UID نسخه ۲ سامانه مودیان (کد HTTP {status})."));

            return ParseInquiryResults(body);
        }

        private string FetchNonce()
        {
            var (status, body) = SendSync(HttpMethod.Get, "nonce", authToken: null, content: null);
            if (status < 200 || status >= 300)
                throw new InvalidOperationException(FormatV2Error(status, body, "دریافت نشست امنیتی (Nonce) از وب سرویس نسخه ۲ ناموفق بود."));

            var trimmed = (body ?? string.Empty).Trim();
            if (trimmed.StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    if (TryGetString(doc.RootElement, "nonce", out var n) && !string.IsNullOrWhiteSpace(n))
                        return n;
                }
                catch (JsonException) { }
            }
            else if (!trimmed.StartsWith('<') && !trimmed.StartsWith('[') && trimmed.Length > 0)
            {
                return trimmed.Trim('"');
            }
            throw new InvalidOperationException("پاسخ نشست امنیتی (Nonce) از سامانه مودیان نسخه ۲ معتبر نبود.");
        }

        private string CreateAuthToken()
        {
            var nonce = FetchNonce();
            var payload = JsonSerializer.Serialize(new { nonce, clientId = _memoryId }, CamelJsonOptions);
            return SignJws(payload);
        }

        private (int Status, string Body) SendSync(HttpMethod method, string relativeUrl, string? authToken, HttpContent? content)
        {
            try
            {
                using var req = new HttpRequestMessage(method, _baseUrl + relativeUrl.TrimStart('/'));
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (!string.IsNullOrEmpty(authToken))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authToken);
                if (content != null)
                    req.Content = content;

                using var res = _http.SendAsync(req).GetAwaiter().GetResult();
                var body = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                return ((int)res.StatusCode, body);
            }
            catch (TaskCanceledException ex)
            {
                throw new InvalidOperationException("زمان پاسخ گویی وب سرویس نسخه ۲ سامانه مودیان تمام شد؛ چند لحظه بعد دوباره تلاش کنید.", ex);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException($"اتصال به وب سرویس نسخه ۲ سامانه مودیان برقرار نشد: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// تبدیل ساختار InvoiceDto (نسخه SDK 0.0.34) به JSON دقیق مطابق قرارداد SDK 2.0.32:
        /// فیلدهای ریالی به long? بدون اعشار (.00)، فیلدهای کسری بدون صفرهای انتهایی بی اثر، و حذف extension خالی.
        /// </summary>
        public static string SerializeInvoiceForV2(InvoiceDto src)
        {
            if (src == null) throw new ArgumentNullException(nameof(src));
            var h = src.Header;
            var projectedHeader = h == null ? null : new
            {
                taxid = h.Taxid,
                indatim = h.Indatim,
                ins = h.Ins,
                indati2m = h.Indati2m,
                inty = h.Inty,
                ft = h.Ft,
                inno = h.Inno,
                irtaxid = h.Irtaxid,
                scln = h.Scln,
                setm = h.Setm,
                tins = h.Tins,
                cap = ToLong(h.Cap),
                bid = h.Bid,
                insp = ToLong(h.Insp),
                tvop = ToLong(h.Tvop),
                bpc = h.Bpc,
                tax17 = ToLong(h.Tax17),
                inp = h.Inp,
                scc = h.Scc,
                billid = h.Billid,
                tprdis = ToLong(h.Tprdis),
                tdis = ToLong(h.Tdis),
                tadis = ToLong(h.Tadis),
                tvam = ToLong(h.Tvam),
                todam = ToLong(h.Todam),
                tbill = ToLong(h.Tbill),
                tob = h.Tob,
                tinb = h.Tinb,
                sbc = h.Sbc,
                bbc = h.Bbc,
                bpn = h.Bpn,
                crn = h.Crn,
                cdcn = h.Cdcn,
                cdcd = h.Cdcd,
                tonw = NormalizeDecimal(h.Tonw),
                torv = ToLong(h.Torv),
                tocv = NormalizeDecimal(h.Tocv),
                tinc = h.Tinc,
                lno = h.Lno,
                lrno = h.Lrno,
                ocu = h.Ocu,
                oci = h.Oci,
                dco = h.Dco,
                dci = h.Dci,
                tid = h.Tid,
                rid = h.Rid,
                lt = h.Lt,
                cno = h.Cno,
                did = h.Did,
                sg = h.Sg,
                asn = h.Asn,
                asd = h.Asd,
                @in = h.In,
                an = h.An,
                insr = h.Insr,
                nti1 = h.Nti1,
                nti2 = h.Nti2
            };

            var projectedBody = src.Body?.Select(b => new
            {
                sstid = b.Sstid,
                sstt = b.Sstt,
                mu = b.Mu,
                am = NormalizeDecimal(b.Am),
                fee = NormalizeDecimal(b.Fee),
                cfee = NormalizeDecimal(b.Cfee),
                cut = b.Cut,
                exr = ToLong(b.Exr),
                prdis = ToLong(b.Prdis),
                dis = ToLong(b.Dis),
                adis = ToLong(b.Adis),
                vra = NormalizeDecimal(b.Vra),
                vam = ToLong(b.Vam),
                odt = b.Odt,
                odr = NormalizeDecimal(b.Odr),
                odam = ToLong(b.Odam),
                olt = b.Olt,
                olr = NormalizeDecimal(b.Olr),
                olam = ToLong(b.Olam),
                consfee = ToLong(b.Consfee),
                spro = ToLong(b.Spro),
                bros = ToLong(b.Bros),
                tcpbs = ToLong(b.Tcpbs),
                cop = ToLong(b.Cop),
                bsrn = b.Bsrn,
                vop = ToLong(b.Vop),
                tsstam = ToLong(b.Tsstam),
                nw = NormalizeDecimal(b.Nw),
                ssrv = ToLong(b.Ssrv),
                sscv = NormalizeDecimal(b.Sscv),
                cui = NormalizeDecimal(b.Cui),
                hs = b.Hs,
                cpr = NormalizeDecimal(b.Cpr),
                sovat = b.Sovat,
                vba = NormalizeDecimal(b.Vba)
            }).ToList();

            var projectedPayments = src.Payments?.Select(p => new
            {
                iinn = p.Iinn,
                acn = p.Acn,
                trmn = p.Trmn,
                trn = p.Trn,
                pcn = p.Pcn,
                pid = p.Pid,
                vatpid = p.Vatpid,
                vatbid = p.Vatbid,
                pdt = p.Pdt,
                pmt = p.Pmt,
                pv = p.Pv
            }).ToList();

            var payload = new
            {
                header = projectedHeader,
                body = projectedBody,
                payments = projectedPayments,
                extension = (object?)null
            };
            return JsonSerializer.Serialize(payload, InvoiceJsonOptions);
        }

        private static long? ToLong(decimal? value)
            => value.HasValue ? (long)Math.Round(value.Value, 0, MidpointRounding.AwayFromZero) : null;

        internal static decimal? NormalizeDecimal(decimal? value)
        {
            if (!value.HasValue) return null;
            if (value.Value == 0m) return 0m;
            var s = value.Value.ToString("0.############################", CultureInfo.InvariantCulture);
            return decimal.Parse(s, CultureInfo.InvariantCulture);
        }

        private static List<InquiryResultModel> ParseInquiryResults(string json)
        {
            var list = new List<InquiryResultModel>();
            if (string.IsNullOrWhiteSpace(json)) return list;

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException("پاسخ استعلام نسخه ۲ سامانه مودیان معتبر (JSON) نبود.", ex);
            }

            using (doc)
            {
                var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var wrapped))
                root = wrapped;
            if (root.ValueKind != JsonValueKind.Array) return list;

            foreach (var el in root.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                TryGetString(el, "referenceNumber", out var refNo);
                TryGetString(el, "uid", out var uid);
                TryGetString(el, "status", out var status);
                TryGetString(el, "packetType", out var packetType);
                TryGetString(el, "fiscalId", out var fiscalId);

                object dataObj = string.Empty;
                if (el.TryGetProperty("data", out var dataProp) || el.TryGetProperty("Data", out dataProp))
                {
                    dataObj = dataProp.ValueKind switch
                    {
                        JsonValueKind.Object or JsonValueKind.Array => dataProp.GetRawText(),
                        JsonValueKind.String => dataProp.GetString() ?? string.Empty,
                        _ => string.Empty
                    };
                }

                    list.Add(new InquiryResultModel(
                        refNo ?? string.Empty,
                        uid ?? string.Empty,
                        status ?? string.Empty,
                        dataObj,
                        packetType ?? string.Empty,
                        fiscalId ?? string.Empty));
                }
            }
            return list;
        }

        private static List<ErrorModel> ParseErrorModels(string body)
        {
            var result = new List<ErrorModel>();
            if (string.IsNullOrWhiteSpace(body) || !body.TrimStart().StartsWith('{')) return result;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in errs.EnumerateArray())
                    {
                        TryGetString(e, "code", out var code);
                        TryGetString(e, "errorCode", out var eCode);
                        TryGetString(e, "message", out var msg);
                        TryGetString(e, "detail", out var detail);
                        var finalCode = code ?? eCode ?? string.Empty;
                        var finalDetail = msg ?? detail ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(finalCode) || !string.IsNullOrWhiteSpace(finalDetail))
                            result.Add(new ErrorModel(finalDetail, finalCode));
                    }
                }
            }
            catch { }
            return result;
        }

        private static string FormatV2Error(int statusCode, string body, string fallback)
        {
            if (!string.IsNullOrWhiteSpace(body) && body.TrimStart().StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    TryGetString(doc.RootElement, "requestTraceId", out var traceId);
                    if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array)
                    {
                        var msgs = new List<string>();
                        foreach (var e in errs.EnumerateArray())
                        {
                            TryGetString(e, "code", out var c);
                            TryGetString(e, "message", out var m);
                            TryGetString(e, "detail", out var d);
                            var text = string.Join(" — ", new[] { c, m, d }.Where(x => !string.IsNullOrWhiteSpace(x)));
                            if (!string.IsNullOrWhiteSpace(text)) msgs.Add(text);
                        }
                        if (msgs.Count > 0)
                        {
                            var msgText = string.Join(" | ", msgs);
                            return string.IsNullOrWhiteSpace(traceId) ? msgText : $"{msgText} (کد پیگیری خطا: {traceId})";
                        }
                    }
                    if (TryGetString(doc.RootElement, "message", out var msg) && !string.IsNullOrWhiteSpace(msg))
                        return msg;
                }
                catch { }
            }
            if (statusCode is 401 or 403)
                return "احراز هویت نسخه ۲ نزد سامانه مودیان تایید نشد؛ تطابق حافظه مالیاتی، کلید خصوصی و گواهی امضا (و تاریخ انقضا) را بررسی کنید.";
            return fallback;
        }

        private static RSA LoadPublicKey(string publicKeyRaw)
        {
            var body = StripPemMarkers(publicKeyRaw, "PUBLIC KEY");
            var rsa = RSA.Create();
            try
            {
                rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(body), out _);
                return rsa;
            }
            catch
            {
                rsa.Dispose();
                throw;
            }
        }

        private static bool TryGetString(JsonElement el, string name, out string? value)
        {
            value = null;
            if (el.ValueKind != JsonValueKind.Object) return false;
            foreach (var p in el.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                {
                    value = p.Value.GetString();
                    return true;
                }
            }
            return false;
        }

        private static string StripPemMarkers(string s, params string[] headers)
        {
            var t = s;
            foreach (var h in headers)
            {
                t = t.Replace($"-----BEGIN {h}-----", "", StringComparison.OrdinalIgnoreCase)
                     .Replace($"-----END {h}-----", "", StringComparison.OrdinalIgnoreCase);
            }
            return new string(t.Where(c => !char.IsWhiteSpace(c)).ToArray());
        }

        private static string Base64UrlEncode(byte[] bytes)
            => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public void Dispose()
        {
            _privateKey.Dispose();
            _certificate.Dispose();
            _serverPublicKey?.Dispose();
        }

        private sealed class V2ServerInfoPayload
        {
            public long ServerTime { get; set; }
            public List<V2PublicKeyPayload>? PublicKeys { get; set; }
        }

        private sealed class V2PublicKeyPayload
        {
            public string? Id { get; set; }
            public string? Key { get; set; }
            public string? Algorithm { get; set; }
            public int? Purpose { get; set; }
        }

        private sealed class V2BatchResponsePayload
        {
            public long Timestamp { get; set; }
            public List<V2PacketResponsePayload>? Result { get; set; }
        }

        private sealed class V2PacketResponsePayload
        {
            public string? Uid { get; set; }
            public string? PacketType { get; set; }
            public string? ReferenceNumber { get; set; }
            public JsonElement? Data { get; set; }
        }
    }
}
