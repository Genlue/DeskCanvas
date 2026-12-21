namespace DeskWidgets.Models;

public record NotesModel
{
    public string FolderName { get; init; } = "备忘录";
    public string? FolderPath { get; init; }
    public string? PinnedNoteFile { get; init; }
}
