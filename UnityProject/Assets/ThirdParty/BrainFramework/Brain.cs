using System;
using UnityEngine;

namespace BrainFrameWork
{
    [Serializable]
    public abstract class Brain
    {
        [SerializeField] private string brainId;

        public string Id => brainId;
    }

    [Serializable]
    public abstract class Brain<TObservation, TResult> : Brain
    {
        public abstract TResult Evaluate(TObservation observation);
    }
}