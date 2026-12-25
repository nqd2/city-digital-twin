using System;
using System.Collections.Generic;

namespace BrainFrameWork
{
    [Serializable]
    public abstract class BrainSelector
    {
    }

    [Serializable]
    public abstract class BrainSelector<TObservation> : BrainSelector
    {
        public abstract string Select(
            TObservation observation,
            IReadOnlyList<string> brainIds);
    }
}