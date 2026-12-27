using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Build.Framework;

namespace FusionModules.Tool.Evaluator;

/// <summary>The task: reads questions from the tool's pipe and answers each, until the tool closes it.</summary>
public sealed class AnswerQuestions : ITask
{
    public IBuildEngine? BuildEngine { get; set; }

    public ITaskHost? HostObject { get; set; }

    /// <summary>The name of the tool's pipe.</summary>
    [Required]
    public string Pipe { get; set; } = "";

    public bool Execute()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(TimeSpan.FromSeconds(30));
            using var reader = new StreamReader(pipe);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            using var projects = new Projects();
            while (reader.ReadLine() is { } line)
            {
                writer.WriteLine(JsonSerializer.Serialize(projects.Read(JsonSerializer.Deserialize<Question>(line)!)));
            }
        }
        catch (IOException)
        {
            // The tool ended.
        }

        return true;
    }
}
