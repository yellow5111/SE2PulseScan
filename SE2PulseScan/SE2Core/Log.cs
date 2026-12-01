using System;
using System.Collections.Concurrent;
using System.IO;

namespace SE2Core;

internal static class Log
{
	private static readonly ConcurrentQueue<string> Queue = new ConcurrentQueue<string>();

	private static readonly object WriterLock = new object();

	private static StreamWriter? _writer;

	public static string Short { get; private set; } = "Plugin";

	public static string? Path { get; private set; }

	public static void Init(string shortName)
	{
		Short = shortName;
		try
		{
			string text = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", shortName);
			Directory.CreateDirectory(text);
			Path = System.IO.Path.Combine(text, $"{shortName}_{DateTime.Now:yyyyMMdd_HHmmss}_{Environment.ProcessId}.log");
			lock (WriterLock)
			{
				_writer = new StreamWriter(Path, append: false)
				{
					AutoFlush = true
				};
			}
		}
		catch
		{
			_writer = null;
		}
	}

	public static void Write(string message)
	{
		Queue.Enqueue($"{DateTime.Now:HH:mm:ss.fff} [{Short}] {message}");
	}

	public static void Flush()
	{
		lock (WriterLock)
		{
			string result;
			while (Queue.TryDequeue(out result))
			{
				try
				{
					_writer?.WriteLine(result);
				}
				catch
				{
				}
			}
		}
	}

	public static void Close()
	{
		Flush();
		lock (WriterLock)
		{
			try
			{
				_writer?.Dispose();
			}
			catch
			{
			}
			_writer = null;
		}
	}
}
