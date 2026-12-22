using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Application;

/// <summary>The paper and its revision are frozen when the user confirms the choice.</summary>
public sealed record AttachmentChoice(Target Target,string Title,string? ContextId)
{
    public static AttachmentChoice Capture(PaperView paper,string? projectId,string? contextId)
    {
        if(paper.Deleted!=null || projectId!=null && !paper.Projects.Contains(projectId))
            throw new WorkbenchException(Failure.TargetChanged);
        return new(new(paper.Id,paper.Revision,projectId),paper.Title,contextId);
    }

    public static PaperView[] Candidates(IEnumerable<PaperView> papers,string? projectId,string query,string? preferred)
    {
        var term=query.Trim();
        var doi=Terms.Doi(term);
        return papers.Where(p=>p.Deleted==null && (projectId==null || p.Projects.Contains(projectId)) &&
            LocalMatch.Field(p,term,doi)!=null)
            .OrderByDescending(p=>p.Id==preferred)
            .ThenByDescending(p=>term.Length>0 && (p.Title.Equals(term,StringComparison.OrdinalIgnoreCase) ||
                (doi.Length>0 && p.Fields.Doi.Equals(doi,StringComparison.OrdinalIgnoreCase))))
            .ThenBy(p=>p.AttachmentId!=null).ThenBy(p=>p.Title).ThenBy(p=>p.Id)
            .Take(50).ToArray();
    }
}
