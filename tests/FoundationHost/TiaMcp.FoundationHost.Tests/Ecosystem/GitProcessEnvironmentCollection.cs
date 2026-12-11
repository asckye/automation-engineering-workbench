using Xunit;

// Classes that start git run alone: GitRepositoryCommandTests sets the process-wide GIT_CONFIG_GLOBAL for one case, which
// every git child of a parallel class would inherit.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GitProcessEnvironmentCollection
{
    public const string Name = "Process-wide Git environment";
}
