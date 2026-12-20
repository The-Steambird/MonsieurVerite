using System.Runtime.ExceptionServices;

namespace MonsieurVerite.Tests;

// WPF elements can only be made on an STA thread, and xunit runs tests on MTA ones.
internal static class Sta
{
    public static void Run(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }
}
