using System.Text;
using System.Text.RegularExpressions;

namespace ResearchWorkbench.Domain;

public static class Terms
{
    public static string Key(string text) => Regex.Replace(text.Normalize(NormalizationForm.FormKC).Trim().Trim('"','“','”'), @"\s+", " ").ToLowerInvariant();
    public static string Doi(string text) => Regex.Replace(Regex.Replace(Key(text), @"^(https?://(dx\.)?doi\.org/|doi:)", ""), @"\s+", "");
    public static bool CanSearch(string text) => text.Length <= 1024 && !Regex.IsMatch(Key(text), @"^[\s\[\]()【】0-9,，、.\-–]*$");
}
