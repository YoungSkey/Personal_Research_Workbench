using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    // Task center visibility is a per-library presentation preference. Never remove TransferJob,
    // WriteReceipt, staging bytes, or a referenced attachment when clearing the list.
    private readonly SemaphoreSlim taskHistoryGate=new(1);
    private string TaskHistoryPath=>Path.Combine(Paths.Home,
        "cleared-tasks-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LibraryId)))+".json");
    private static bool Finished(Transfer job)=>job.State is Stage.Complete or Stage.Failed or Stage.Cancelled;

    private async Task<HashSet<string>> ReadClearedTasksAsync()
    {
        if(!File.Exists(TaskHistoryPath))return new(StringComparer.Ordinal);
        try
        {
            var values=JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(TaskHistoryPath))
                ??throw new JsonException();
            if(values.Any(string.IsNullOrEmpty))throw new JsonException();
            return new(values,StringComparer.Ordinal);
        }
        catch(JsonException) {return new(StringComparer.Ordinal);}
    }

    public async Task<Transfer[]> TaskCenterJobsAsync()
    {
        await taskHistoryGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var cleared=await ReadClearedTasksAsync().ConfigureAwait(false);
            var jobs=await JobsAsync().ConfigureAwait(false);
            return jobs.Where(j=>!Finished(j) || !cleared.Contains(j.Id)).ToArray();
        }
        finally{taskHistoryGate.Release();}
    }

    public async Task<int> ClearTaskHistoryAsync(string? jobId=null)
    {
        await taskHistoryGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var cleared=await ReadClearedTasksAsync().ConfigureAwait(false);
            // Re-read the durable state under the visibility lock. Pending and in-flight jobs
            // are always visible; retry creates a new job and keeps its original relationship.
            var jobs=await JobsAsync().ConfigureAwait(false);
            var ids=jobs.Where(j=>Finished(j) && (jobId==null || j.Id==jobId) && !cleared.Contains(j.Id))
                .Select(j=>j.Id).ToArray();
            if(ids.Length==0)return 0;
            cleared.UnionWith(ids);
            Directory.CreateDirectory(Paths.Home);
            var temp=TaskHistoryPath+"."+Keys.New()+".tmp";
            try
            {
                await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(cleared.OrderBy(x=>x))).ConfigureAwait(false);
                File.Move(temp,TaskHistoryPath,true);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
            return ids.Length;
        }
        finally{taskHistoryGate.Release();}
    }
}