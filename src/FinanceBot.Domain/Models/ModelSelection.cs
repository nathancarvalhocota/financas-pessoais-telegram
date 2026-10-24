namespace FinanceBot.Domain.Models;

public sealed class ModelSelection
{
    public const int GlobalId = 1;

    private ModelSelection() { }

    public int Id { get; private set; } = GlobalId;
    public string Model { get; private set; } = ModelCatalog.DefaultModel;

    public static ModelSelection Create(string model)
    {
        var selection = new ModelSelection();
        selection.Select(model);
        return selection;
    }

    public void Select(string model)
    {
        if (!ModelCatalog.Contains(model))
            throw new ArgumentException("Model must belong to the supported catalog.", nameof(model));

        Model = model;
    }
}
