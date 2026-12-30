namespace ShipMate.Application.Ai.Define;

public static class DefinePrompts
{
    public const string SystemInstructionFile = "define-analysis.system.md";
    public const string SchemaFile = "define-analysis.schema.json";

    // The first run asks before any feature is written: its own instruction and schema.
    public const string QuestionsInstructionFile = "define-questions.system.md";
    public const string QuestionsSchemaFile = "define-questions.schema.json";
}
