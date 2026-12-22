namespace ResearchWorkbench.Application;

public static class LocalMatch
{
    public static string? Field(PaperView p,string term,string doi="")
    {
        if(term=="")return "";
        bool Has(string? s)=>s?.Contains(term,StringComparison.OrdinalIgnoreCase)==true;
        if(Has(p.Fields.Doi) || Has(p.Identifiers) || doi!="" &&
            (p.Fields.Doi==doi || p.Identifiers.Split('\n').Contains(doi)))return "DOI";
        if(Has(p.Title))return "题名";
        if(Has(p.Fields.Authors))return "作者";
        if(Has(p.Fields.Year?.ToString()))return "年份";
        if(Has(p.Fields.Venue))return "刊物";
        if(Has(p.Fields.Abstract))return "摘要";
        if(Has(p.Fields.Note))return HasTag(p.Fields.Note,term)?"标签":"笔记";
        return Has(p.Extracts)?"摘录 / 评论":null;
    }
    private static bool HasTag(string text,string term)=>text.Contains("#"+term.TrimStart('#'),StringComparison.OrdinalIgnoreCase);
}
