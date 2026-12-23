using System;

namespace EOS.API
{
    /// <summary>
    /// Public API for saving, loading, and deleting per-player JSON data in EOS Player Data Storage (cloud saves).
    /// </summary>
    public interface IEOSStorageAPI
    {
        /// <summary>
        /// Returns <c>true</c> if the specified cloud file has already been loaded into the local cache.
        /// </summary>
        /// <param name="filename">The cloud storage file name.</param>
        bool IsFileLoaded(string filename);

        /// <summary>
        /// Serializes an object to JSON and uploads it to the local player's EOS cloud storage.
        /// </summary>
        /// <typeparam name="T">The serializable data type to save.</typeparam>
        /// <param name="filename">The cloud storage file name.</param>
        /// <param name="data">The data object to serialize and save.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void SaveJson<T>(string filename, T data, Action<bool, string> onComplete = null);

        /// <summary>
        /// Downloads a JSON file from the local player's EOS cloud storage and deserializes it into <typeparamref name="T"/>.
        /// </summary>
        /// <typeparam name="T">The target type to deserialize into.</typeparam>
        /// <param name="filename">The cloud storage file name.</param>
        /// <param name="onComplete">Callback invoked with <c>(success, loadedData, errorMessage)</c>. If the file does not exist, <c>errorMessage</c> is <c>"NotFound"</c>.</param>
        void LoadJson<T>(string filename, Action<bool, T, string> onComplete);

        /// <summary>
        /// Deletes a file from the local player's EOS cloud storage.
        /// </summary>
        /// <param name="filename">The cloud storage file name to delete.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void DeleteFile(string filename, Action<bool, string> onComplete = null);
    }
}
