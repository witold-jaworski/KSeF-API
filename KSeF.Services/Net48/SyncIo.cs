using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace KSeF.Services.Net48
{
	//Przerywanie operacji na potokach synchronicznych (PipeOptions.None).
	//W .NET Framework CancellationToken nie przerywa trwającego odczytu, zapisu, ani czekania na Klienta. .NET 9 robi to funkcją Windows,
	//i tak samo działają metody tej klasy: na potoku nie zostaje żadna rozpoczęta operacja, która mogłaby zablokować jego zamknięcie.
	internal static class SyncIo
	{
		private const int ERROR_NOT_FOUND = 1168; //nie ma (jeszcze) operacji do przerwania
		private const int RETRY_DELAY = 10; //ms

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool CancelIoEx(SafePipeHandle pipe, IntPtr overlapped);

		public static Task<string?> ReadLineAsync(this StreamReader reader, CancellationToken cancel)
			=> RunAsync<string?>(() => reader.ReadLineAsync(), reader.BaseStream as PipeStream, cancel);

		public static Task WriteLineAsync(this StreamWriter writer, StringBuilder text, CancellationToken cancel)
			=> RunAsync(async () => { await writer.WriteLineAsync(text.ToString()).ConfigureAwait(false); return true; }, writer.BaseStream as PipeStream, cancel);

		//Wywoływana przez Compat.WaitForConnectionAsync()
		public static Task WaitForConnectionAsync(NamedPipeServerStream pipe, CancellationToken cancel)
			=> RunAsync(() => Task.Run(() => { pipe.WaitForConnection(); return true; }), pipe, cancel);

		private static async Task<T> RunAsync<T>(Func<Task<T>> start, PipeStream? pipe, CancellationToken cancel)
		{
			cancel.ThrowIfCancellationRequested();
			var handle = pipe?.SafePipeHandle;
			var operation = start();
			using var registration = cancel.Register(Cancel);
			try
			{
				return await operation.ConfigureAwait(false);
			}
			catch (Exception ex) when (cancel.IsCancellationRequested && ex is IOException or OperationCanceledException)
			{
				throw new OperationCanceledException(ex.Message, ex, cancel);
			}

			//Token może zostać anulowany, zanim operacja rozpocznie się na dobre, dlatego ponawiam próby aż do jej zakończenia
			void Cancel()
			{
				try
				{
					while (handle != null && !operation.IsCompleted)
					{
						if (!CancelIoEx(handle, IntPtr.Zero) && Marshal.GetLastWin32Error() != ERROR_NOT_FOUND) break;
						Thread.Sleep(RETRY_DELAY);
					}
				}
				catch (ObjectDisposedException) { } //potok został już zamknięty
			}
		}
	}
}
