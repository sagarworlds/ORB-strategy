using OrbBot.Core.Domain;

namespace OrbBot.Adapters.Fyers;

/// <summary>Finds the Fyers symbol of an option. Only the catalog knows them, because they come from the listed contracts.</summary>
public interface IFyersSymbolResolver
{
    /// <summary>Looks up an option's Fyers symbol.</summary>
    /// <param name="instrument">The canonical option.</param>
    /// <param name="symbol">The Fyers symbol when known.</param>
    /// <returns>True when the symbol is known.</returns>
    bool TryResolve(InstrumentRef instrument, out string symbol);
}
