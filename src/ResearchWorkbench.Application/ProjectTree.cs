namespace ResearchWorkbench.Application;

/// <summary>Read-only projection of direct project links. Paths are presentation text, never identifiers.</summary>
public sealed class ProjectTree
{
    public sealed class Node(ProjectRef project)
    {
        public ProjectRef Project {get;}=project;
        public Node? Parent {get;internal set;}
        public int Depth {get;internal set;}
        internal List<Node> Children {get;}=[];
        internal HashSet<string> PaperIds {get;}=new(StringComparer.Ordinal);
        public bool HasChildren=>Children.Count!=0;
        public int Count=>PaperIds.Count;
        public bool Includes(string paperId)=>PaperIds.Contains(paperId);
        public bool IsWithin(string id)
        {
            for(Node? n=this;n!=null;n=n.Parent)
                if(n.Project.Id==id)return true;
            return false;
        }
    }

    private readonly Dictionary<string,Node> nodes;
    private readonly List<Node> roots=[];
    public Node? Find(string? id)=>id==null?null:nodes.GetValueOrDefault(id);

    public ProjectTree(IEnumerable<ProjectRef> projects,IEnumerable<PaperView> papers)
    {
        nodes=projects.ToDictionary(p=>p.Id,p=>new Node(p),StringComparer.Ordinal);
        foreach(var node in nodes.Values.OrderBy(n=>n.Project.Name,StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(n=>n.Project.Id,StringComparer.Ordinal))
        {
            node.Parent=Find(node.Project.ParentId);
            (node.Parent?.Children??roots).Add(node);
        }
        int visited=0;
        foreach(var node in Visible(new HashSet<string>()))
        {
            node.Depth=node.Parent==null?0:node.Parent.Depth+1;
            visited++;
        }
        if(visited!=nodes.Count)throw new InvalidOperationException("课题层级中存在循环。");
        // A paper can be linked to several siblings and their parent. Count it once on each path.
        foreach(var paper in papers)
        {
            if(paper.Deleted!=null)continue;
            foreach(string id in paper.Projects)
                for(var node=Find(id);node!=null && node.PaperIds.Add(paper.Id);node=node.Parent){}
        }
    }

    public IEnumerable<Node> Visible(IReadOnlySet<string> collapsed)
    {
        var pending=new Stack<Node>(roots.AsEnumerable().Reverse());
        while(pending.TryPop(out var node))
        {
            yield return node;
            if(collapsed.Contains(node.Project.Id))continue;
            for(int i=node.Children.Count-1;i>=0;i--)pending.Push(node.Children[i]);
        }
    }
}
