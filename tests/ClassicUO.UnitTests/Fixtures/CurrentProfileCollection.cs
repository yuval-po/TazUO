using Xunit;

namespace ClassicUO.UnitTests.Fixtures;

/// <summary>
/// Serializes the tests that plant <see cref="ClassicUO.Configuration.ProfileManager.CurrentProfile" />,
/// which is process-wide static state xUnit would otherwise let two test classes fight over. No
/// fixture: the collection exists only for the ordering.
/// </summary>
/// <remarks>
/// Not parallelized: a collection only orders the classes inside it, and xUnit runs separate collections
/// side by side - so without this, another collection could reach the same state at the same time.
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public class CurrentProfileCollection
{
    public const string Name = "CurrentProfile collection";
}
