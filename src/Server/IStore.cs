using System;

namespace Pisonet.Server
{
    // Both the JSON store and the MySQL store implement this, so Api.cs
    // never cares where the data lives.
    public interface IStore
    {
        Db Db { get; }
        T Read<T>(Func<Db, T> f);
        void Mutate(Action<Db> f);
        T MutateR<T>(Func<Db, T> f);
    }
}
