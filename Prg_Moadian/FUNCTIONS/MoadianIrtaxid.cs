namespace Prg_Moadian.FUNCTIONS
{
    /// <summary>
    /// شماره مالیاتی فاکتور در HEAD_LST_EXTENDED.irtaxid بعد از پاسخ SUCCESS؛ فرم مودیان آن را برای برگشتی و اصلاحی بعدی
    /// پیشنهاد می دهد.
    ///
    /// فقط ارسال سامانه اصلی (TAXDTL.ApiTypeSent = 1) آن را می نویسد. ارسال آزمایشی (سندباکس) قبلا شماره مرجع اصلی را با
    /// شماره سندباکس عوض می کرد و برگشتی یا اصلاحی بعدی روی سامانه اصلی شماره آزمایشی را پیشنهاد می داد
    /// (فاکتور 8119 یزدسپار، 2026-12-12).
    /// </summary>
    public static class MoadianIrtaxid
    {
        /// <param name="where">
        /// شرط پیدا کردن ردیف های TAXDTL با نام مستعار t، مثلا «t.IDD = @IDD»؛ فقط با AND. OR پذیرفته نیست، چون بی پرانتز شرط
        /// سامانه اصلی را دور می زد (پرانتز را FakeDb ِ تست لینوکسی نمی خواند).
        /// </param>
        public static string UpdateSql(string where)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(where, @"\bOR\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new ArgumentException("شرط irtaxid فقط با AND ساخته می شود.", nameof(where));
            return $@"
UPDATE hle
SET hle.irtaxid = t.Taxid
FROM dbo.HEAD_LST_EXTENDED hle
INNER JOIN dbo.TAXDTL t ON hle.NUMBER = t.NUMBER AND hle.TGU = t.TAG
WHERE {where} AND t.Taxid IS NOT NULL AND t.ApiTypeSent = 1";
        }
    }
}
