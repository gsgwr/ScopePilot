using ScopePilot.Domain;

namespace ScopePilot.Services;

public sealed record ApiDocumentGuideline(string Key, string Label, string Guidance);

public static class ApiDocumentGuidelines
{
    public static IReadOnlyList<ApiDocumentGuideline> Selected(GuidelineSelectionOptions options)
    {
        var selected = new List<ApiDocumentGuideline>();
        if (options.WebAppPentestGuidelines)
            selected.Add(new(nameof(options.WebAppPentestGuidelines), "WebAppPentestGuidelines 第1.2版",
                "仕様に記載された業務操作の前提条件、必要な入力、状態変更の有無を下書きの確認事項に反映する。"));
        if (options.OwaspTop10)
            selected.Add(new(nameof(options.OwaspTop10), "OWASP Top 10:2025",
                "操作に明記された利用者・ロール・テナントの範囲や対象データの所有条件を挙げ、利用予定のロールとの対応を確認する。"));
        if (options.Asvs)
            selected.Add(new(nameof(options.Asvs), "OWASP ASVS 5.0",
                "文書指定の認証方式・スコープ、必須項目、値の型・範囲・形式を根拠に、通常の入力例と必要な置換値を確認する。"));
        if (options.Wstg)
            selected.Add(new(nameof(options.Wstg), "OWASP WSTG 4.2",
                "各入力点の名前と位置（パス、クエリ、ヘッダー、Cookie、本文）、メソッド、メディア型を仕様の該当箇所と照合する。"));
        if (options.Aisvs)
            selected.Add(new(nameof(options.Aisvs), "OWASP AISVS 1.0",
                "操作の説明にAI機能の利用が明記されている場合に限り、モデルに渡る入力項目や参照データの範囲を文書から特定する。"));
        if (options.CloudNativeTop10)
            selected.Add(new(nameof(options.CloudNativeTop10), "OWASP Cloud Native Application Security Top 10",
                "対象操作に関係するクラウドネイティブ構成が文書に明記されている場合に限り、サービス間の認証や管理操作に必要な権限を照合する。"));
        if (options.Ds221)
            selected.Add(new(nameof(options.Ds221), "デジタル庁 DS-221",
                "公共部門の対象システムなど案件への適用根拠が文書にある場合に限り、業務上の利用主体・手続・権限条件を照合する。"));
        return selected;
    }
}
