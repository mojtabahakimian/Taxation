using System;
using System.Collections.Generic;
using System.Linq;
using Prg_Moadian.CNNMANAGER;
using Prg_Moadian.SQLMODELS;

namespace Prg_Moadian.FUNCTIONS
{
    /// <summary>
    /// چند حافظه مالیاتی در یک دیتابیس (هلدینگ یا واحدهای استانی).
    ///
    /// حافظه پیش فرض همان SAZMAN (MEMORYID، MEMORYIDsand، PRIVIATEKEY، Dcertificate) است و رفتار قبلی دست نمی خورد.
    /// حافظه های دیگر در MOADIAN_MEMORY اند، هر کدام با کلید و گواهی خودش، و هر بخش (DEPART.DEPATMAN) در
    /// MOADIAN_MEMORY_DEPART حداکثر به یک حافظه وصل است. یک حافظه چند بخش می گیرد.
    ///
    /// • فاکتور: حافظه از بخش فاکتور فروش (HEAD_LST TAG 13، اگر نبود همان تگ ارسال) پیدا می شود.
    /// • هر کاری که از روی شماره مالیاتی است (استعلام، اصلاحی، ابطالی، ارسال مجدد): حافظه از شش حرف اول Taxid
    ///   (GenerateTaxId با clientId شروع می کند).
    ///
    /// تا جدول ها نباشند یا بخشی وصل نباشد، همه چیز مثل قبل از SAZMAN می رود. متن SQL ِ <see cref="ForInvoiceSql"/>
    /// در Safir (Server/Moadian/MoadianMemoryService.cs) هم هست؛ هر دو یکی بمانند.
    /// </summary>
    public static class MoadianMemories
    {
        public sealed class Profile
        {
            public int ID { get; set; }
            public string? TITLE { get; set; }
            public string? MEMORYID { get; set; }
            public string? MEMORYIDsand { get; set; }
            public string? PRIVIATEKEY { get; set; }
            public string? Dcertificate { get; set; }
        }

        private const string Exists = "OBJECT_ID('dbo.MOADIAN_MEMORY', 'U') IS NOT NULL AND OBJECT_ID('dbo.MOADIAN_MEMORY_DEPART', 'U') IS NOT NULL";

        private const string Columns = @"m.ID, CAST(m.TITLE AS nvarchar(100)) TITLE, CAST(m.MEMORYID AS nvarchar(50)) MEMORYID,
                   CAST(m.MEMORYIDsand AS nvarchar(50)) MEMORYIDsand, CAST(m.PRIVIATEKEY AS nvarchar(max)) PRIVIATEKEY,
                   CAST(m.Dcertificate AS nvarchar(max)) Dcertificate";

        /// <summary>حافظه فاکتور از بخش آن. null = حافظه SAZMAN.</summary>
        public const string ForInvoiceSql = @"
            SELECT TOP (1) " + Columns + @"
            FROM dbo.MOADIAN_MEMORY m
            JOIN dbo.MOADIAN_MEMORY_DEPART d ON d.MEM_ID = m.ID
            WHERE ISNULL(m.ACTIVE, 1) = 1
              AND d.DEPATMAN = (SELECT TOP (1) h.DEPATMAN FROM dbo.HEAD_LST h
                                WHERE h.NUMBER = @number AND h.TAG IN (13, @tag) AND h.DEPATMAN IS NOT NULL
                                ORDER BY CASE WHEN h.TAG = 13 THEN 0 ELSE 1 END)";

        /// <summary>حافظه یک شماره مالیاتی از شش حرف اول آن. null = حافظه SAZMAN.</summary>
        public const string ForTaxIdSql = @"
            SELECT TOP (1) " + Columns + @"
            FROM dbo.MOADIAN_MEMORY m
            WHERE LTRIM(RTRIM(m.MEMORYID)) = @prefix OR LTRIM(RTRIM(m.MEMORYIDsand)) = @prefix
            ORDER BY m.ID";

        private static bool HasTables(CL_CCNNMANAGER db)
            => db.DoGetDataSQL<int>($"SELECT CASE WHEN {Exists} THEN 1 ELSE 0 END").FirstOrDefault() == 1;

        public static Profile? ForInvoice(CL_CCNNMANAGER db, long number, int tag)
            => HasTables(db) ? db.DoGetDataSQL<Profile>(ForInvoiceSql, new { number, tag }).FirstOrDefault() : null;

        public static Profile? ForTaxId(CL_CCNNMANAGER db, string? taxId)
        {
            var prefix = TaxIdPrefix(taxId);
            if (prefix is null || !HasTables(db)) return null;
            return db.DoGetDataSQL<Profile>(ForTaxIdSql, new { prefix }).FirstOrDefault();
        }

        /// <summary>شش حرف اول شماره مالیاتی = شناسه حافظه (GenerateTaxId).</summary>
        public static string? TaxIdPrefix(string? taxId)
        {
            var t = taxId?.Trim();
            return string.IsNullOrEmpty(t) || t.Length < 6 ? null : t.Substring(0, 6);
        }

        /// <summary>
        /// حافظه، کلید و گواهی همان ردیف SAZMAN را با حافظه بخش عوض می کند؛ بقیه ستون ها (سریال، سال، شماره اقتصادی) همان می مانند.
        /// null یعنی حافظه SAZMAN و چیزی عوض نمی شود.
        /// </summary>
        public static void Apply(SAZMAN? saz, Profile? p)
        {
            if (saz is null || p is null) return;
            saz.MEMORYID = p.MEMORYID ?? "";
            saz.MEMORYIDsand = p.MEMORYIDsand ?? "";
            saz.PRIVIATEKEY = p.PRIVIATEKEY ?? "";
            saz.Dcertificate = p.Dcertificate!;
        }

        /// <summary>کلید گروه: ۰ = حافظه SAZMAN، وگرنه MOADIAN_MEMORY.ID.</summary>
        public static int KeyOf(Profile? p) => p?.ID ?? 0;

        /// <summary>
        /// فاکتورهای یک ارسال گروهی به تفکیک حافظه؛ ترتیب فاکتورها در هر گروه همان ترتیب ورودی است.
        /// </summary>
        public static List<(Profile? Profile, List<long> Numbers)> GroupInvoices(CL_CCNNMANAGER db, IEnumerable<long> numbers, int tag)
        {
            var list = numbers.ToList();
            if (list.Count == 0 || !HasTables(db))
                return new List<(Profile?, List<long>)> { (null, list) };

            var groups = new List<(Profile? Profile, List<long> Numbers)>();
            foreach (var n in list)
            {
                var p = db.DoGetDataSQL<Profile>(ForInvoiceSql, new { number = n, tag }).FirstOrDefault();
                var i = groups.FindIndex(g => KeyOf(g.Profile) == KeyOf(p));
                if (i < 0) groups.Add((p, new List<long> { n }));
                else groups[i].Numbers.Add(n);
            }
            return groups;
        }

        /// <summary>عنوان حافظه برای پیام ها.</summary>
        public static string Describe(Profile? p)
            => p is null ? "حافظه اصلی شرکت" : $"حافظه «{(string.IsNullOrWhiteSpace(p.TITLE) ? p.MEMORYID : p.TITLE!.Trim())}»";
    }
}
