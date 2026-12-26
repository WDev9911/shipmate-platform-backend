namespace ShipMate.Application.Exceptions;

public class ProductDefinitionChangedException : AppException
{
    public override string ErrorCode => "PRODUCT_DEFINITION_CHANGED";
    public override int StatusCode => 409;

    public ProductDefinitionChangedException()
        : base("The product definition was just changed by someone else. Reload and try again.")
    {
    }
}
