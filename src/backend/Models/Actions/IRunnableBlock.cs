using Hell.Backend.Services;

namespace Hell.Backend.Models.Actions;

public interface IRunnableBlock
{
    bool IsExecuted { get; set; }
    Task Run(string workspace, FileSystemService fs);
    void Clear();
}