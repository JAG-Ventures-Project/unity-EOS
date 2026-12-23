using System;
using EOS.Notification;

namespace EOS.API
{
    /// <summary>
    /// Public API for displaying user-facing notifications and plugging in a custom notification UI handler.
    /// </summary>
    public interface IEOSNotificationAPI
    {
        /// <summary>
        /// Displays a notification message to the user through the active handler or default notification UI.
        /// </summary>
        /// <param name="message">The text message to display.</param>
        /// <param name="type">The severity/style of the notification (Normal, Warning, or Error).</param>
        /// <param name="onResult">Optional callback invoked with <c>true</c> (confirmed) or <c>false</c> (dismissed/cancelled).</param>
        void Show(string message, NotificationType type = NotificationType.Normal, Action<bool> onResult = null);

        /// <summary>
        /// Registers a custom <see cref="INotification"/> handler to override the default notification UI.
        /// </summary>
        /// <param name="handler">The custom notification handler implementation.</param>
        void SetHandler(INotification handler);

        /// <summary>
        /// Clears any custom notification handler, falling back to the default notification UI.
        /// </summary>
        void ClearHandler();
    }
}
