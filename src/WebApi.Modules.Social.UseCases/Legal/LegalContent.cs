using System.Net;
using System.Text;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Legal;

public enum LegalPageKind { Privacy, Terms, DataDeletion, DeletionStatus, NotReady }

/// <summary>
/// The public details of the organisation that runs the platform apps, as the pages show them. Only what the pages need: legal names, the
/// domain and the contact mailbox. <see cref="Complete"/> is false while anything is missing, and the pages then say so instead of showing blanks.
/// </summary>
public sealed record LegalProfile(string? NameAr, string? NameEn, string? Domain, string? Mailbox, IReadOnlyList<string> Missing, DateTimeOffset? RefreshedAt)
{
    public bool Complete => Missing.Count == 0;

    public string? Name(string lang) => lang == LegalLanguage.Ar ? NameAr ?? NameEn : NameEn ?? NameAr;
}

/// <summary>Facts the policy states (taken from settings, never invented) and where the pages live.</summary>
public sealed record LegalFacts(int CommentRetentionDays, bool ReadsComments, string PrivacyUrl, string TermsUrl, string DeletionUrl, string StatusUrl);

/// <summary>What the status page shows about one request: no names, tokens or user ids, only the state, the dates and the count.</summary>
public sealed record DeletionStatusView(string Code, string Status, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, int AccountsRemoved);

public static class LegalLanguage
{
    public const string Ar = "ar";
    public const string En = "en";

    /// <summary>Arabic unless English is asked for (the platform's default language).</summary>
    public static string Pick(string? lang) => string.Equals(lang?.Trim(), En, StringComparison.OrdinalIgnoreCase) ? En : Ar;
}

/// <summary>
/// Draws the legal pages as plain HTML (no script, no external file, right-to-left for Arabic through <c>dir</c> and logical CSS properties).
/// Every value that came from outside is HTML-encoded. The wording is a working draft to be read by the organisation's lawyer; it states only what
/// the module does.
/// </summary>
public static class LegalPageRenderer
{
    public const string ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? "");

    public static string Render(LegalPageKind kind, string? language, LegalProfile profile, LegalFacts facts, DeletionStatusView? status = null, string? lookedUpCode = null)
    {
        var lang = LegalLanguage.Pick(language);
        var ar = lang == LegalLanguage.Ar;
        var name = profile.Name(lang);
        var sections = kind switch
        {
            LegalPageKind.Privacy => Privacy(ar, name, profile, facts),
            LegalPageKind.Terms => Terms(ar, name, profile),
            LegalPageKind.DataDeletion => Deletion(ar, name, profile, facts),
            LegalPageKind.DeletionStatus => StatusSections(ar, status, lookedUpCode),
            _ => NotReady(ar, profile)
        };
        var title = kind switch
        {
            LegalPageKind.Privacy => ar ? "سياسة الخصوصية" : "Privacy policy",
            LegalPageKind.Terms => ar ? "شروط الخدمة" : "Terms of service",
            LegalPageKind.DataDeletion => ar ? "حذف البيانات" : "Data deletion",
            LegalPageKind.DeletionStatus => ar ? "حالة طلب حذف البيانات" : "Data deletion request status",
            _ => ar ? "الصفحة غير جاهزة بعد" : "This page is not ready yet"
        };

        var html = new StringBuilder();
        html.Append("<!doctype html>\n<html lang=\"").Append(lang).Append("\" dir=\"").Append(ar ? "rtl" : "ltr").Append("\">\n<head>\n<meta charset=\"utf-8\">\n");
        html.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>").Append(E(title)).Append(name is null ? "" : " — " + E(name)).Append("</title>\n");
        html.Append("<style>body{font-family:system-ui,'Segoe UI',Tahoma,Arial,sans-serif;line-height:1.7;max-inline-size:46rem;margin-inline:auto;padding:1.25rem;color:#1b1b1b;background:#fff}");
        html.Append("h1{font-size:1.6rem;margin-block:.5rem 1rem}h2{font-size:1.15rem;margin-block:1.5rem .4rem}ul{padding-inline-start:1.4rem}");
        html.Append("nav{display:flex;flex-wrap:wrap;gap:.25rem 1rem;margin-block-end:1rem;font-size:.95rem}.notice{border-inline-start:.3rem solid #b3261e;background:#fdf1f0;padding:.6rem 1rem;margin-block:1rem}");
        html.Append("dl{display:grid;grid-template-columns:max-content 1fr;gap:.25rem 1rem}dt{font-weight:600}code{unicode-bidi:isolate;direction:ltr;word-break:break-all}input,button{font:inherit;padding:.35rem .6rem}");
        html.Append("footer{margin-block-start:2rem;font-size:.85rem;color:#555}</style>\n</head>\n<body>\n");

        html.Append("<nav>");
        html.Append("<a href=\"").Append(E(facts.PrivacyUrl)).Append(Lang(facts.PrivacyUrl, lang)).Append("\">").Append(ar ? "الخصوصية" : "Privacy").Append("</a>");
        html.Append("<a href=\"").Append(E(facts.TermsUrl)).Append(Lang(facts.TermsUrl, lang)).Append("\">").Append(ar ? "الشروط" : "Terms").Append("</a>");
        html.Append("<a href=\"").Append(E(facts.DeletionUrl)).Append(Lang(facts.DeletionUrl, lang)).Append("\">").Append(ar ? "حذف البيانات" : "Data deletion").Append("</a>");
        html.Append("<a lang=\"").Append(ar ? "en" : "ar").Append("\" href=\"?").Append(OtherLanguageQuery(lookedUpCode, status, ar)).Append("\">").Append(ar ? "English" : "العربية").Append("</a>");
        html.Append("</nav>\n<main>\n<h1>").Append(E(title)).Append("</h1>\n");

        if (kind is LegalPageKind.Privacy or LegalPageKind.Terms or LegalPageKind.DataDeletion && !profile.Complete)
            html.Append("<p class=\"notice\">").Append(E(ar
                ? "تفاصيل الجهة المشغّلة لهذه الخدمة غير مكتملة بعد، ولذلك قد تكون بعض البيانات أدناه ناقصة. الناقص: " + string.Join("، ", profile.Missing)
                : "The details of the organisation that runs this service are not complete yet, so some details below may be missing. Missing: " + string.Join(", ", profile.Missing))).Append("</p>\n");

        foreach (var (heading, body) in sections)
        {
            if (heading is not null) html.Append("<h2>").Append(E(heading)).Append("</h2>\n");
            foreach (var paragraph in body) html.Append(paragraph.StartsWith('<') ? paragraph : "<p>" + paragraph + "</p>").Append('\n');
        }
        html.Append("</main>\n<footer>");
        if (name is not null) html.Append(E(name));
        if (profile.RefreshedAt is { } at) html.Append(" · ").Append(E(ar ? "تاريخ آخر تأكيد لتفاصيل الجهة: " : "Organisation details last confirmed: ")).Append(E(at.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        html.Append("</footer>\n</body>\n</html>\n");
        return html.ToString();
    }

    private static string Lang(string url, string lang) => (url.Contains('?') ? "&amp;" : "?") + "lang=" + lang;

    private static string OtherLanguageQuery(string? code, DeletionStatusView? status, bool ar) =>
        "lang=" + (ar ? "en" : "ar") + (code is { Length: > 0 } c ? "&amp;code=" + Uri.EscapeDataString(c) : status is not null ? "&amp;code=" + Uri.EscapeDataString(status.Code) : "");

    private static string Mail(LegalProfile p, bool ar) =>
        p.Mailbox is { Length: > 0 } m ? $"<a href=\"mailto:{E(m)}\">{E(m)}</a>" : E(ar ? "(عنوان البريد غير مضبوط بعد)" : "(contact mailbox not set yet)");

    private static List<(string? Heading, string[] Body)> Privacy(bool ar, string? name, LegalProfile p, LegalFacts f)
    {
        var who = name is null ? (ar ? "الجهة المشغّلة" : "the operating organisation") : E(name); // encoded here: every paragraph below is already HTML
        var comments = f.ReadsComments
            ? (ar ? $"التعليقات التي يتركها القرّاء على المنشورات التي نشرناها (اسم العرض العام للكاتب ونص التعليق ووقته)، وتُحفظ مدة أقصاها {f.CommentRetentionDays} يومًا ثم تُحذف."
                  : $"The comments readers left on the posts we published (the author's public display name, the text and the time); they are kept for at most {f.CommentRetentionDays} days and then deleted.")
            : (ar ? "لا نقرأ تعليقات القرّاء ما لم تُفعَّل هذه الميزة لحساب معيّن، وعندها تُحذف بعد المدة المضبوطة."
                  : "We do not read readers' comments unless the feature is switched on for an account, and then they are deleted after the configured period.");
        return ar
        ?
        [
            ("من نحن", [$"تُدير {who} خدمة نشر على وسائل التواصل الاجتماعي تتيح لغرف الأخبار نشر أخبارها على فيسبوك وإنستغرام ويوتيوب وإكس ولينكدإن وتيك توك وتيليغرام من لوحة واحدة.",
                         "<p>" + E("للتواصل بشأن الخصوصية: ") + Mail(p, true) + (p.Domain is null ? "" : " · " + E(p.Domain)) + "</p>"]),
            ("البيانات التي نحتفظ بها", ["<ul><li>" + E("عند ربط حساب: رقم الحساب أو الصفحة أو القناة واسمها على الشبكة، ورمز الإذن الذي تصدره الشبكة (يُحفظ مشفّرًا في خزنة أسرار ولا يُعرض لأحد)، ومعرّف الشخص الذي سجّل الدخول لدى الشبكة (حيث تُوفّره) ولا نستعمله إلا لنجد الحساب إذا طلب ذلك الشخص حذف بياناته، ومن ربط الحساب ومتى.")
                + "</li><li>" + E("عند النشر: نص الخبر المنشور ورابطه وعنوان صورته، ومعرّف المنشور ورابطه لدى الشبكة، وحالته ووقته.")
                + "</li><li>" + E("أعداد المشاهدات والإعجابات والمشاركات والتعليقات للمنشورات التي نشرناها.")
                + "</li><li>" + E(comments)
                + "</li><li>" + E("سجل تدقيق بالإجراءات (من فعل ماذا ومتى) لأغراض الأمان.") + "</li></ul>"]),
            ("ما لا نجمعه", ["لا نطلب كلمات مرور حساباتك على الشبكات، ولا نقرأ الرسائل الخاصة أو قوائم الأصدقاء أو جهات الاتصال، ولا نبني ملفات إعلانية، ولا نبيع البيانات."]),
            ("كيف نستخدمها", ["نستخدمها لنشر ما تطلب نشره، وعرض نتائجه لفريق التحرير، وحماية الخدمة، والوفاء بالتزاماتنا القانونية، ولا نستخدمها لغير ذلك."]),
            ("مع من نشاركها", ["نرسل إلى الشبكة التي ربطتها فقط ما تطلب نشره. وقد نستعين بمزوّدي استضافة يعملون وفق تعليماتنا. ولا نشاركها مع أحد غير ذلك إلا بموجب التزام قانوني."]),
            ("مدة الاحتفاظ", ["يُحذف رمز الإذن فور فصل الحساب. ويبقى سجل المنشورات ما دامت غرفة الأخبار تحتفظ به. وتُحذف التعليقات بعد المدة المذكورة أعلاه أو عند سحب الخبر إن كان هذا الخيار مفعّلًا. ويُحفظ سجل التدقيق لأغراض الأمان."]),
            ("حقوقك وحذف بياناتك", ["<p>" + E("يمكنك فصل الحساب من صفحة «الحسابات»، أو إزالة التطبيق من إعدادات حسابك على فيسبوك أو إنستغرام فيصلنا طلب حذف تلقائي، أو مراسلتنا. التفاصيل في صفحة ") + $"<a href=\"{E(f.DeletionUrl)}{Lang(f.DeletionUrl, "ar")}\">" + E("حذف البيانات") + "</a>.</p>"]),
            ("الأمان", ["تُحفظ رموز الإذن في خزنة أسرار، وتُنقل البيانات عبر اتصال مشفّر، ويقتصر الوصول على أصحاب الصلاحية."]),
            ("الأطفال", ["الخدمة موجّهة إلى المؤسسات الإعلامية ولا تستهدف الأطفال."]),
            ("التعديلات", ["قد نعدّل هذه السياسة، وتُنشر النسخة الحالية دائمًا في هذه الصفحة."]),
            ("التواصل", ["<p>" + Mail(p, true) + "</p>"])
        ]
        :
        [
            ("Who we are", [$"{who} runs a social publishing service that lets newsrooms publish their stories to Facebook, Instagram, YouTube, X, LinkedIn, TikTok and Telegram from one place.",
                            "<p>" + E("Privacy contact: ") + Mail(p, false) + (p.Domain is null ? "" : " · " + E(p.Domain)) + "</p>"]),
            ("What we keep", ["<ul><li>" + E("When an account is connected: the id and name of the account, page or channel on the network; the permission token the network issues (stored encrypted in a secret vault and shown to nobody); the network's identifier of the person who signed in (where the network provides one), used only to find the account if that person asks the network to delete their data; who connected it and when.")
                + "</li><li>" + E("When we publish: the text and link of the published story, the address of its image, the network's id and link for the post, its state and time.")
                + "</li><li>" + E("The numbers of views, likes, shares and comments of the posts we published.")
                + "</li><li>" + E(comments)
                + "</li><li>" + E("An audit log of actions (who did what and when), for security.") + "</li></ul>"]),
            ("What we do not collect", ["We do not ask for your passwords on the networks, read private messages, friend lists or contacts, build advertising profiles, or sell data."]),
            ("How we use it", ["To publish what you ask us to publish, to show the newsroom how it did, to keep the service secure and to meet legal obligations. Nothing else."]),
            ("Who we share it with", ["We send to a network only what you ask us to publish there. We may use hosting providers who act on our instructions. We share it with nobody else except where the law requires it."]),
            ("How long we keep it", ["The permission token is deleted as soon as the account is disconnected. The history of posts stays while the newsroom keeps it. Comments are deleted after the period stated above, or when the story is unpublished where that option is on. The audit log is kept for security."]),
            ("Your rights and deleting your data", ["<p>" + E("You can disconnect the account on the Accounts page, remove the app in your Facebook or Instagram settings (which sends us a deletion request automatically), or write to us. Details are on the ") + $"<a href=\"{E(f.DeletionUrl)}{Lang(f.DeletionUrl, "en")}\">" + E("data deletion") + "</a> " + E("page.") + "</p>"]),
            ("Security", ["Permission tokens are kept in a secret vault, data travels over encrypted connections and access is limited to people with the right permission."]),
            ("Children", ["The service is for news organisations and is not directed at children."]),
            ("Changes", ["We may change this policy; the current version is always on this page."]),
            ("Contact", ["<p>" + Mail(p, false) + "</p>"])
        ];
    }

    private static List<(string? Heading, string[] Body)> Terms(bool ar, string? name, LegalProfile p)
    {
        var who = name is null ? (ar ? "الجهة المشغّلة" : "the operating organisation") : E(name); // encoded here: every paragraph below is already HTML
        return ar
        ?
        [
            ("القبول", [$"باستخدامك خدمة النشر الاجتماعي التي تُشغّلها {who} فإنك توافق على هذه الشروط. وإن كنت تستخدمها نيابةً عن مؤسسة فإنك تقرّ بأنك مخوَّل بالتزامها."]),
            ("الخدمة", ["تتيح الخدمة ربط حسابات مؤسستك على شبكات التواصل ونشر أخبارها عليها، وجدولة المنشورات، ومتابعة نتائجها."]),
            ("الحسابات والصلاحيات", ["اربط فقط حسابات تملكها أو أنت مفوَّض بإدارتها. وأنت مسؤول عن المحتوى الذي تنشره وعن الأشخاص الذين تمنحهم صلاحية النشر."]),
            ("شروط الشبكات", ["يخضع استخدامك لكل شبكة أيضًا لشروطها وسياساتها (مثل شروط منصة Meta وشروط خدمات Google API وYouTube وشروط إكس ولينكدإن وتيك توك وتيليغرام). وعند تعارضها مع هذه الشروط تسود شروط الشبكة في ما يخصها."]),
            ("الاستخدام المقبول", ["لا تستعمل الخدمة لنشر محتوى مخالف للقانون أو مضلِّل أو مزعج، ولا لتجاوز حدود الشبكات أو التحايل على مراجعاتها."]),
            ("التوفر والتغيير", ["قد تتغير واجهات الشبكات أو تتوقف، وقد نغيّر الخدمة أو نوقفها. لا نضمن توفرها دون انقطاع ولا قبول الشبكة لكل منشور."]),
            ("البيانات والخصوصية", ["تُعالَج البيانات وفق سياسة الخصوصية المنشورة، ويمكنك حذفها كما هو موضح في صفحة حذف البيانات."]),
            ("الإنهاء", ["يمكنك فصل أي حساب في أي وقت. ويجوز لنا تعليق الوصول عند مخالفة هذه الشروط."]),
            ("حدود المسؤولية", ["تُقدَّم الخدمة كما هي. وبالقدر الذي يسمح به القانون، لا نتحمل مسؤولية الخسائر غير المباشرة أو الناتجة عن قرارات الشبكات."]),
            ("القانون المطبّق", [$"تخضع هذه الشروط للقانون المطبّق على {who}."]),
            ("التواصل", ["<p>" + Mail(p, true) + "</p>"])
        ]
        :
        [
            ("Acceptance", [$"By using the social publishing service run by {who} you agree to these terms. If you use it for an organisation, you confirm you are authorised to bind it."]),
            ("The service", ["The service connects your organisation's accounts on social networks, publishes its stories to them, schedules posts and shows how they did."]),
            ("Accounts and permissions", ["Connect only accounts you own or are authorised to manage. You are responsible for the content you publish and for the people you let publish."]),
            ("The networks' terms", ["Your use of each network is also governed by its own terms and policies (for example the Meta Platform Terms, the Google API Services and YouTube terms, and the terms of X, LinkedIn, TikTok and Telegram). Where they conflict with these terms, the network's terms prevail for that network."]),
            ("Acceptable use", ["Do not use the service to publish unlawful, misleading or abusive content, to exceed a network's limits or to get around its reviews."]),
            ("Availability and changes", ["Networks may change or withdraw their interfaces, and we may change or stop the service. We do not promise uninterrupted availability or that a network will accept every post."]),
            ("Data and privacy", ["Data is handled as the published privacy policy says, and you can delete it as the data deletion page explains."]),
            ("Ending", ["You can disconnect any account at any time. We may suspend access if these terms are broken."]),
            ("Limits of liability", ["The service is provided as it is. As far as the law allows, we are not liable for indirect losses or for decisions made by the networks."]),
            ("Governing law", [$"These terms are governed by the law that applies to {who}."]),
            ("Contact", ["<p>" + Mail(p, false) + "</p>"])
        ];
    }

    private static List<(string? Heading, string[] Body)> Deletion(bool ar, string? name, LegalProfile p, LegalFacts f)
    {
        var form = $"<form method=\"get\" action=\"{E(f.StatusUrl)}\"><input type=\"hidden\" name=\"lang\" value=\"{(ar ? "ar" : "en")}\"><label>{E(ar ? "رمز التأكيد: " : "Confirmation code: ")}<input name=\"code\" size=\"34\" maxlength=\"32\" required pattern=\"[0-9a-fA-F]{{32}}\" dir=\"ltr\"></label> <button>{E(ar ? "تحقّق" : "Check")}</button></form>";
        return ar
        ?
        [
            ("كيف تحذف بياناتك", ["<ol><li>" + E("فيسبوك وإنستغرام: افتح إعدادات حسابك ← التطبيقات والمواقع الإلكترونية (أو الأنشطة والتطبيقات) ← أزل هذا التطبيق. ترسل Meta إلينا طلب حذف تلقائيًا فنفصل حساباتك التي ربطتها بواسطة هذا التطبيق، ونحذف رموز الإذن والتعليقات والأعداد المحفوظة لها، ونمنحك رمز تأكيد.")
                + "</li><li>" + E("تيك توك: أزل هذا التطبيق من إعدادات حسابك في تيك توك. ترسل تيك توك إشعارًا إلينا فنفصل الحسابات التي ربطتها بواسطة هذا التطبيق (وقد ألغت تيك توك الرمز بنفسها). وإذا حذفت حسابك في تيك توك نحذف أيضًا التعليقات والأعداد المحفوظة له.")
                + "</li><li>" + E("مسؤول غرفة الأخبار: افصل الحساب من صفحة «الحسابات». يُحذف رمز الإذن هنا فورًا، ولدى إكس ولينكدإن وتيك توك ويوتيوب نطلب من الشبكة أيضًا إلغاء الرمز. وإذا تعذّر الوصول إلى الشبكة نعيد المحاولة ونحذف الرمز هنا بعد ست محاولات على الأكثر؛ ولا ينتظر الفصل ردّ الشبكة أبدًا.")
                + "</li><li>" + E("إكس ولينكدإن ويوتيوب: يمكنك أيضًا سحب الإذن من إعدادات حسابك على الشبكة. لا تُعلمنا هذه الشبكات بذلك، فراسلنا على ") + Mail(p, true) + E(" مع اسم الشبكة والحساب ليفصل مسؤول غرفة الأخبار الحساب.")
                + "</li><li>" + E("تيليغرام: لا يوجد تسجيل دخول لإزالته. فصل الحساب يحذف رمز البوت هنا، وليس في تيليغرام أمر لإلغاء الرمز، فألغِ رمز البوت عبر BotFather (‎/revoke‎) أو أزل البوت من القناة إن أردت أن يتوقف عمله فيها.") + "</li></ol>"]),
            ("ما الذي نحذفه", ["رموز الإذن المخزّنة، ومعرّفك لدى الشبكة، والتعليقات التي قرأناها على منشورات الحساب، وأعداد المشاهدات المحفوظة له. ويبقى سجل المنشورات نفسها (أخبار المؤسسة) وسجل التدقيق دون أي رمز أو معرّف شخصي."]),
            ("تحقق من حالة طلبك", ["أدخل رمز التأكيد الذي حصلت عليه:", form])
        ]
        :
        [
            ("How to delete your data", ["<ol><li>" + E("Facebook and Instagram: open your account settings → Apps and Websites (or Activity and apps) → remove this app. Meta sends us a deletion request automatically; we disconnect the accounts you connected through this app, delete the permission tokens, the comments and the numbers kept for them, and give you a confirmation code.")
                + "</li><li>" + E("TikTok: remove this app in your TikTok settings. TikTok tells us, and we disconnect the accounts you connected through this app (TikTok has already revoked the token). If you deleted your TikTok account, we also delete the comments and the numbers kept for it.")
                + "</li><li>" + E("A newsroom administrator: disconnect the account on the Accounts page. Its permission token is deleted here at once, and for X, LinkedIn, TikTok and YouTube we also ask the network to revoke it. If the network cannot be reached we try again and delete the token here after at most six tries; disconnecting never waits for the network.")
                + "</li><li>" + E("X, LinkedIn, YouTube: you can also remove the permission in your account settings on that network. These networks do not tell us when you do, so write to ") + Mail(p, false) + E(" with the network and the account name, and a newsroom administrator disconnects the account.")
                + "</li><li>" + E("Telegram: there is no sign-in to remove. Disconnecting the account deletes the bot token here; Telegram has no call to revoke it, so revoke the bot's token with BotFather (/revoke) or remove the bot from the channel if you want it to stop working there.") + "</li></ol>"]),
            ("What we delete", ["The stored permission tokens, your identifier on the network, the comments we read on the account's posts and the numbers kept for them. The history of the posts themselves (the organisation's stories) and the audit log stay, without any token or personal identifier."]),
            ("Check the status of your request", ["Enter the confirmation code you were given:", form])
        ];
    }

    private static List<(string? Heading, string[] Body)> StatusSections(bool ar, DeletionStatusView? s, string? code)
    {
        if (s is null)
            return [(null, [ar ? "لا يوجد طلب بهذا الرمز. تأكد من نسخه كاملًا (32 خانة)." : "There is no request with this code. Check that you copied all of it (32 characters)."])];
        var state = s.Status switch
        {
            "completed" => ar ? "اكتمل الحذف." : "The deletion is complete.",
            "failed" => ar ? "تعذّر إكمال الحذف في المحاولة الأخيرة وستُعاد المحاولة تلقائيًا." : "The last attempt could not finish; it will be tried again automatically.",
            _ => ar ? "استلمنا الطلب ولم يكتمل الحذف بعد." : "We received the request; the deletion has not finished yet."
        };
        var dates = System.Globalization.CultureInfo.InvariantCulture;
        return
        [
            (null, [state]),
            (null, ["<dl><dt>" + E(ar ? "رمز التأكيد" : "Confirmation code") + "</dt><dd><code>" + E(s.Code) + "</code></dd>"
                + "<dt>" + E(ar ? "تاريخ الطلب" : "Requested") + "</dt><dd>" + E(s.RequestedAt.ToString("yyyy-MM-dd HH:mm 'UTC'", dates)) + "</dd>"
                + (s.CompletedAt is { } done ? "<dt>" + E(ar ? "تاريخ الاكتمال" : "Completed") + "</dt><dd>" + E(done.ToString("yyyy-MM-dd HH:mm 'UTC'", dates)) + "</dd>"
                    + "<dt>" + E(ar ? "الحسابات المفصولة" : "Accounts disconnected") + "</dt><dd>" + s.AccountsRemoved + "</dd>" : "")
                + "</dl>"])
        ];
    }

    private static List<(string? Heading, string[] Body)> NotReady(bool ar, LegalProfile p) =>
    [
        (null, [ar ? "هذه الصفحة غير متاحة بعد لأن بيانات الجهة التي تُشغّل الخدمة غير مكتملة، ولا نريد أن نعرض نصًّا ناقصًا أو مختلقًا."
                   : "This page is not available yet because the details of the organisation that runs the service are incomplete, and we will not show blanks or made-up text."]),
        (ar ? "الناقص" : "What is missing", ["<ul>" + string.Concat(p.Missing.Select(m => "<li>" + E(m) + "</li>")) + "</ul>"])
    ];
}
