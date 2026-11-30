using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace CrossModCompat
{
    // Compare by actual reference.
    // Unity's cursed == override fakes destroyed objects as null and destroys dictionary keys.
    internal sealed class ReferenceComparer<T> : IEqualityComparer<T>
        where T : class
    {
        internal static readonly ReferenceComparer<T> Instance = new ReferenceComparer<T>();

        public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

        public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
