using System;
using Microsoft.AspNetCore.Http;

namespace KhanLogistics.Services
{
    /// <summary>
    /// Non-breaking session and authorization helper that preserves existing intranet access
    /// while enforcing role checks whenever a user logs in via Users/Login.
    /// </summary>
    public static class PaymentSessionHelper
    {
        public const string SessionUserKey = "LoggedUserName";
        public const string SessionRoleKey = "LoggedUserRole";
        private const string SessionOwnerMarkerKey = "PaymentPreviewSessionMarker";

        public static string GetCurrentUserName(HttpContext httpContext)
        {
            string? sessionUser = httpContext.Session?.GetString(SessionUserKey);
            if (!string.IsNullOrWhiteSpace(sessionUser))
                return sessionUser.Trim();

            string? identityName = httpContext.User?.Identity?.Name;
            return !string.IsNullOrWhiteSpace(identityName) ? identityName.Trim() : "Admin";
        }

        public static string? GetCurrentUserRole(HttpContext httpContext)
        {
            return httpContext.Session?.GetString(SessionRoleKey);
        }

        public static bool IsAuthorizedForPaymentDeletion(HttpContext httpContext)
        {
            string? sessionRole = GetCurrentUserRole(httpContext);
            if (string.IsNullOrWhiteSpace(sessionRole))
            {
                return false;
            }

            string trimmedRole = sessionRole.Trim();
            return string.Equals(trimmedRole, "Admin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmedRole, "Accounts", StringComparison.OrdinalIgnoreCase);
        }

        public static string EnsurePreviewOwnerKey(HttpContext httpContext)
        {
            if (string.IsNullOrEmpty(httpContext.Session.GetString(SessionOwnerMarkerKey)))
            {
                httpContext.Session.SetString(SessionOwnerMarkerKey, Guid.NewGuid().ToString("N"));
            }
            string userName = GetCurrentUserName(httpContext);
            return $"{userName}::{httpContext.Session.Id}";
        }

        public static string GetPreviewOwnerKey(HttpContext httpContext)
        {
            string userName = GetCurrentUserName(httpContext);
            return $"{userName}::{httpContext.Session.Id}";
        }
    }
}
