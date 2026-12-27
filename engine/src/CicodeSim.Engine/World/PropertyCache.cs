using System.Collections.Generic;

namespace CicodeSim.World
{
    /// <summary>The tag and equipment properties a client has of its servers: a call that reads this
    /// cache (CachedMode 1) finds a property only once it has been loaded, and starts loading it.</summary>
    public sealed class PropertyCache
    {
        /// <summary>How long a property takes to arrive.</summary>
        public const double LoadMs = 20;

        private readonly Dictionary<(object Of, string Name), double> _arrives =
            new Dictionary<(object, string), double>();

        /// <summary>The property is here.</summary>
        public bool Has(object of, string name, double now) =>
            _arrives.Count > 0 && _arrives.TryGetValue((of, name), out double at) && now >= at;

        /// <summary><see cref="Has"/>, and its loading starts when it was never asked for.</summary>
        public bool Ask(object of, string name, double now)
        {
            if (_arrives.TryGetValue((of, name), out double at))
                return now >= at;
            _arrives[(of, name)] = now + LoadMs;
            return false;
        }

        /// <summary>A call that went to the server left its answer here.</summary>
        public void Keep(object of, string name, double now)
        {
            if (!_arrives.TryGetValue((of, name), out double at) || at > now)
                _arrives[(of, name)] = now;
        }
    }
}
