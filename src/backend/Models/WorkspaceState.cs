namespace Hell.Backend.Models;

public class WorkspaceState
{
    public List<(string RelativePath, FileStateTag Tag)> FileStates { get; set; } = [];
    public List<(FeatureFlags Feature, FileStateTag Tag)> FeatureStates { get; set; } = [];
    public List<string> ExpandedDirs { get; set; } = [];
}