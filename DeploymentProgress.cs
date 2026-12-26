namespace Hd2Mod
{
    internal enum DeploymentPhase { Verify, Prepare, ApplyFiles, Commit }

    internal sealed class DeploymentProgress
    {
        internal readonly DeploymentPhase Phase;
        internal readonly int CompletedSteps, TotalSteps, ProcessedFiles, TotalFiles;
        internal readonly string Item;

        internal DeploymentProgress(DeploymentPhase phase, int completed = 0, int total = 0,
            int processedFiles = 0, int totalFiles = 0, string item = null)
        {
            Phase = phase;
            CompletedSteps = completed;
            TotalSteps = total;
            ProcessedFiles = processedFiles;
            TotalFiles = totalFiles;
            Item = item;
        }
    }
}
