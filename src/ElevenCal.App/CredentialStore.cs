using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using ElevenCal.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Credentials;

namespace ElevenCal;

/// <summary>Keeps passwords in the Windows Credential Manager, encrypted for the signed-in user.</summary>
internal sealed unsafe class CredentialStore : ISecretStore
{
    public string? Read(Guid accountId)
    {
        if (!PInvoke.CredRead(Target(accountId), CRED_TYPE.CRED_TYPE_GENERIC, out CREDENTIALW* credential))
        {
            var error = Marshal.GetLastPInvokeError();
            return error == (int)WIN32_ERROR.ERROR_NOT_FOUND ? null : throw new IOException(new Win32Exception(error).Message);
        }

        try
        {
            return Encoding.UTF8.GetString(credential->CredentialBlob, (int)credential->CredentialBlobSize);
        }
        finally
        {
            PInvoke.CredFree(credential);
        }
    }

    public void Write(Guid accountId, string secret)
    {
        var blob = Encoding.UTF8.GetBytes(secret);
        fixed (char* target = Target(accountId), user = Environment.UserName)
        fixed (byte* data = blob)
        {
            var credential = new CREDENTIALW
            {
                Type = CRED_TYPE.CRED_TYPE_GENERIC,
                TargetName = target,
                UserName = user,
                CredentialBlob = data,
                CredentialBlobSize = (uint)blob.Length,
                Persist = CRED_PERSIST.CRED_PERSIST_LOCAL_MACHINE,
            };
            if (!PInvoke.CredWrite(in credential, 0))
                throw new CalendarException("Windows could not save the password: " + new Win32Exception().Message);
        }
    }

    public void Delete(Guid accountId) => PInvoke.CredDelete(Target(accountId), CRED_TYPE.CRED_TYPE_GENERIC);

    private static string Target(Guid accountId) => $"11cal/{accountId:N}";
}
