namespace LAFConfigurator.Services
{
    public interface IGenerationStep
    {
        void Execute(GenerationContext context);
    }
}