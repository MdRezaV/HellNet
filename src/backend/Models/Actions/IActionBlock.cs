using Hell.Backend.Services;

namespace Hell.Backend.Models.Actions;

public interface IActionBlock
{
    bool IsApplied { get; set; }
    Task Apply(string workspace, FileSystemService fs);
    Task UnApply(string workspace, FileSystemService fs);
    void Clear();
}