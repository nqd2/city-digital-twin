using System;
using System.Collections.Generic;
using BrainFrameWork;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Non-throwing scope lookup and upsert helpers for BrainFrameWork.BrainRuntime,
    /// addressing the missing TryGetScope/HasScope/GetOrCreateScope API in upstream v1.
    /// </summary>
    public static class BrainRuntimeExtensions
    {
        /// <summary>
        /// Safely retrieves a typed BrainScope without throwing KeyNotFoundException or InvalidOperationException.
        /// Returns false if runtime is null, scopeId is empty, the scope does not exist,
        /// or the scope exists with incompatible TObservation/TResult types.
        /// </summary>
        public static bool TryGetScope<TObservation, TResult>(
            this BrainRuntime runtime,
            string scopeId,
            out BrainScope<TObservation, TResult> scope)
        {
            scope = null;
            if (runtime == null || string.IsNullOrWhiteSpace(scopeId))
                return false;

            try
            {
                scope = runtime.GetScope<TObservation, TResult>(scopeId);
                return scope != null;
            }
            catch (KeyNotFoundException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Returns true if the runtime contains a scope with the given ID and compatible generic types.
        /// </summary>
        public static bool HasScope<TObservation, TResult>(
            this BrainRuntime runtime,
            string scopeId)
        {
            return TryGetScope<TObservation, TResult>(runtime, scopeId, out _);
        }

        /// <summary>
        /// Returns an existing compatible scope or creates and registers a new one if absent.
        /// Throws InvalidOperationException if a scope with the same ID already exists with different types.
        /// </summary>
        public static BrainScope<TObservation, TResult> GetOrCreateScope<TObservation, TResult>(
            this BrainRuntime runtime,
            string scopeId)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));

            if (string.IsNullOrWhiteSpace(scopeId))
                throw new ArgumentException("A scope ID is required.", nameof(scopeId));

            if (TryGetScope<TObservation, TResult>(runtime, scopeId, out var existing))
                return existing;

            return runtime.CreateScope<TObservation, TResult>(scopeId);
        }
    }
}
