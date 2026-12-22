using System.Text.RegularExpressions;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    public Citation ParseCitation(string text,Site source)
    {
        var rows=ParseEntries(text,source);
        return rows is [{Fields:not null,Error:""}] ? rows[0].Fields! : throw new WorkbenchException(Failure.InvalidInput);
    }

    public ParsedEntry[] ParseEntries(string text,Site source)
    {
        if(text.Length>2_000_000) throw new WorkbenchException(Failure.TooLarge);
        text=text.TrimStart('\uFEFF').Replace("\r\n","\n").Replace('\r','\n');
        var markers=Regex.Matches(text,@"(?im)(?:^|(?<=[})]))[ \t]*(?:@\w+\s*[{(]|TY\s*-)").Select(m=>m.Index).ToList();
        if(markers.Count==0) markers.Add(0);
        markers.Add(text.Length);
        var result=new List<ParsedEntry>();
        for(int i=0;i<markers.Count-1;i++)
        {
            var part=text[markers[i]..markers[i+1]].Trim();
            if(Regex.IsMatch(part,@"(?i)^@(comment|string|preamble)\b"))continue;
            try
            {
                if(part.Length>128000)throw new FormatException();
                var c=part.StartsWith('@') ? BibTeX(part,source) : Ris(part,source);
                result.Add(Terms.CanSearch(c.Title)?new(c):new(c,"缺少题名，请先校对。"));
            }
            catch(FormatException){result.Add(new(null,"引文格式不完整，请检查括号或字段。"));}
        }
        return result.Count>0?result.ToArray():[new(null,"没有可识别的引文。")];
    }

    private static int? YearOf(string value) =>
        int.TryParse(Regex.Match(value,@"\b[12][0-9]{3}\b").Value,out int year)?year:null;

    private static Citation Ris(string text,Site source)
    {
        var fields=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
        string key="";
        foreach(string line in text.Split('\n'))
        {
            var m=Regex.Match(line,@"^\s*(\w{2})\s*-\s*(.*)$");
            if(m.Success)
            {
                key=m.Groups[1].Value;
                if(!fields.TryGetValue(key,out var list))fields[key]=list=[];
                list.Add(m.Groups[2].Value.Trim());
            }
            else if(key!="" && line.Trim().Length>0)fields[key][^1]+=" "+line.Trim();
        }
        if(fields.Count==0)throw new FormatException();
        string Value(params string[] keys) => keys.Where(fields.ContainsKey)
            .Select(k=>string.Join("; ",fields[k])).FirstOrDefault()??"";
        string pages=Value("SP");
        if(Value("EP") is {Length:>0} end)pages+="-"+end;
        return new(Value("TI","T1","CT"),Value("AU","A1"),YearOf(Value("PY","Y1","DA")),Value("DO"),"",source,
            Value("JO","JF","T2","JA"),Value("VL"),Value("IS"),pages,Value("AB","N2"));
    }

    private static Citation BibTeX(string text,Site source)
    {
        int i=text.IndexOf(',');
        if(i<0 || text[^1] is not ('}' or ')'))throw new FormatException();
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        void Skip(){while(i<text.Length && char.IsWhiteSpace(text[i]))i++;}
        while(i<text.Length-1)
        {
            if(text[i++]!=',')throw new FormatException();
            Skip();
            if(i==text.Length-1)break;
            int start=i;
            while(i<text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '-'))i++;
            string name=text[start..i];
            Skip();
            if(name.Length==0 || i>=text.Length-1 || text[i++]!='=')throw new FormatException();
            Skip();
            if(i>=text.Length-1)throw new FormatException();
            bool quoted=text[i]=='"',group=text[i]=='{';
            if(quoted || group)i++;
            start=i;
            int depth=0;
            while(i<text.Length-1)
            {
                char c=text[i];
                if(c=='\\' && i+1<text.Length-1){i+=2;continue;}
                if(depth==0 && (group?c=='}':quoted?c=='"':c==','))break;
                if(c=='{')depth++;
                if(c=='}' && --depth<0)throw new FormatException();
                i++;
            }
            if((group || quoted) && i==text.Length-1)throw new FormatException();
            string value=text[start..i];
            if(name.Equals("author",StringComparison.OrdinalIgnoreCase))
            {
                var authors=new List<string>();
                int offset=0;
                depth=0;
                for(int n=0;n<value.Length;n++)
                {
                    if(value[n]=='\\'){n++;continue;}
                    if(value[n]=='{')depth++;
                    if(value[n]=='}')depth--;
                    if(depth!=0 || n==0 || n+3>=value.Length || !char.IsWhiteSpace(value[n-1]) ||
                        !char.IsWhiteSpace(value[n+3]) || !value.AsSpan(n,3).Equals("and",StringComparison.OrdinalIgnoreCase))continue;
                    authors.Add(value[offset..n].Trim());
                    offset=n+3;
                }
                authors.Add(value[offset..].Trim());
                value=string.Join("; ",authors);
            }
            fields[name]=Regex.Replace(DecodeBib(value),@"\s+"," ").Trim();
            if(group || quoted)i++;
            Skip();
        }
        string Get(string key)=>fields.GetValueOrDefault(key,"");
        return new(Get("title"),Get("author"),YearOf(Get("year")+ " "+Get("date")),Get("doi"),"",source,
            fields.GetValueOrDefault("journal",Get("booktitle")),Get("volume"),Get("number"),Get("pages"),Get("abstract"));
    }
}
