using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Plugins.Interfaces;
using ArchiSteamFarm.Steam;

namespace ArchiSteamFarm.CustomPlugins.BotScheduler;
internal sealed partial class BotSchedulerPlugin : IBotCommand, IPlugin
{
	private enum ScheduleAction : byte
	{
		Start,
		Stop
	}

	private static class Localization
	{
		internal static readonly IReadOnlyDictionary<string, string> Texts = Load();

		private static Dictionary<string, string> Load()
		{
			Dictionary<string, string> dictionary = LoadLanguageFile("en-EN");
			string name = CultureInfo.CurrentUICulture.Name;
			foreach (string languageCandidate in GetLanguageCandidates(name))
			{
				Dictionary<string, string> dictionary2 = LoadLanguageFile(languageCandidate);
				foreach (KeyValuePair<string, string> item in dictionary2)
				{
					dictionary[item.Key] = item.Value;
				}
			}
			return dictionary;
		}

		private static IEnumerable<string> GetLanguageCandidates(string cultureName)
		{
			if (!string.IsNullOrWhiteSpace(cultureName))
			{
				yield return cultureName;
			}
			switch (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)
			{
			case "de":
				yield return "de-DE";
				break;
			case "en":
				yield return "en-EN";
				break;
			case "es":
				yield return "es-ES";
				break;
			case "fr":
				yield return "fr-FR";
				break;
			case "ru":
				yield return "ru-RU";
				break;
			}
		}

		private static Dictionary<string, string> LoadLanguageFile(string languageName)
		{
			Dictionary<string, string> dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
			string path = Path.Combine(Path.GetDirectoryName(typeof(BotSchedulerPlugin).Assembly.Location) ?? AppContext.BaseDirectory, "Localization", languageName + ".json");
			if (!File.Exists(path))
			{
				return dictionary;
			}
			string input = File.ReadAllText(path);
			foreach (Match item in JsonKeyValueRegex().Matches(input))
			{
				dictionary[UnescapeJsonString(item.Groups["key"].Value)] = UnescapeJsonString(item.Groups["value"].Value);
			}
			return dictionary;
		}
	}

	private sealed class ScheduleEntry
	{
		public string Name { get; set; } = "";

		public string StartCron { get; set; } = "";

		public string StopCron { get; set; } = "";

		public string BotNames { get; set; } = "";

		public bool Enabled { get; set; } = true;

		public string? LastStartFireKey { get; set; }

		public string? LastStopFireKey { get; set; }
	}

	private sealed class CronSchedule
	{
		private readonly CronField DaysOfMonth;

		private readonly CronField DaysOfWeek;

		private readonly CronField Hours;

		private readonly CronField Minutes;

		private readonly CronField Months;

		private CronSchedule(CronField minutes, CronField hours, CronField daysOfMonth, CronField months, CronField daysOfWeek)
		{
			Minutes = minutes;
			Hours = hours;
			DaysOfMonth = daysOfMonth;
			Months = months;
			DaysOfWeek = daysOfWeek;
		}

		public bool IsMatch(DateTime dateTime)
		{
			int dayOfWeek = (int)dateTime.DayOfWeek;
			return Minutes.Contains(dateTime.Minute) && Hours.Contains(dateTime.Hour) && DaysOfMonth.Contains(dateTime.Day) && Months.Contains(dateTime.Month) && DaysOfWeek.Contains(dayOfWeek);
		}

		public static bool TryParse(string expression, out CronSchedule? schedule, out string? error)
		{
			schedule = null;
			error = null;
			string[] array = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (array.Length != 5)
			{
				error = Text("CronFiveFields");
				return false;
			}
			if (!CronField.TryParse(array[0], 0, 59, out CronField cronField, out error))
			{
				return false;
			}
			if (!CronField.TryParse(array[1], 0, 23, out CronField cronField2, out error))
			{
				return false;
			}
			if (!CronField.TryParse(array[2], 1, 31, out CronField cronField3, out error))
			{
				return false;
			}
			if (!CronField.TryParse(array[3], 1, 12, out CronField cronField4, out error))
			{
				return false;
			}
			if (!CronField.TryParse(array[4], 0, 7, out CronField cronField5, out error, normalizeSunday: true))
			{
				return false;
			}
			schedule = new CronSchedule(cronField, cronField2, cronField3, cronField4, cronField5);
			return true;
		}

		public override string ToString()
		{
			return $"{Minutes} {Hours} {DaysOfMonth} {Months} {DaysOfWeek}";
		}
	}

	private sealed class CronField
	{
		private readonly SortedSet<int> Values;

		private CronField(SortedSet<int> values)
		{
			Values = values;
		}

		public bool Contains(int value)
		{
			return Values.Contains(value);
		}

		public static bool TryParse(string field, int min, int max, out CronField? cronField, out string? error, bool normalizeSunday = false)
		{
			cronField = null;
			error = null;
			SortedSet<int> sortedSet = new SortedSet<int>();
			string[] array = field.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			foreach (string part in array)
			{
				if (!TryAddPart(part, min, max, sortedSet, out error, normalizeSunday))
				{
					return false;
				}
			}
			if (sortedSet.Count == 0)
			{
				error = Text("CronEmptyField", field);
				return false;
			}
			cronField = new CronField(sortedSet);
			return true;
		}

		private static bool TryAddPart(string part, int min, int max, SortedSet<int> values, out string? error, bool normalizeSunday)
		{
			error = null;
			string[] array = part.Split('/', StringSplitOptions.TrimEntries);
			if (array.Length > 2)
			{
				error = Text("CronInvalidStepExpression", part);
				return false;
			}
			int result = 1;
			if (array.Length == 2 && (!int.TryParse(array[1], NumberStyles.None, CultureInfo.InvariantCulture, out result) || result < 1))
			{
				error = Text("CronInvalidStepValue", part);
				return false;
			}
			string text = array[0];
			int value;
			int value2;
			if (text == "*")
			{
				value = min;
				value2 = max;
			}
			else if (text.Contains('-', StringComparison.Ordinal))
			{
				string[] array2 = text.Split('-', StringSplitOptions.TrimEntries);
				if (array2.Length != 2 || !TryParseValue(array2[0], min, max, normalizeSunday, out value) || !TryParseValue(array2[1], min, max, normalizeSunday, out value2) || value > value2)
				{
					error = Text("CronInvalidRange", part);
					return false;
				}
			}
			else
			{
				if (!TryParseValue(text, min, max, normalizeSunday, out value))
				{
					error = Text("CronInvalidValue", part);
					return false;
				}
				value2 = value;
			}
			for (int i = value; i <= value2; i = checked(i + result))
			{
				values.Add((!normalizeSunday || i != 7) ? i : 0);
			}
			return true;
		}

		private static bool TryParseValue(string valueText, int min, int max, bool normalizeSunday, out int value)
		{
			if (!int.TryParse(valueText, NumberStyles.None, CultureInfo.InvariantCulture, out value))
			{
				return false;
			}
			if (normalizeSunday && value == 7)
			{
				return true;
			}
			return value >= min && value <= max;
		}

		public override string ToString()
		{
			StringBuilder stringBuilder = new StringBuilder();
			foreach (int value in Values)
			{
				if (stringBuilder.Length > 0)
				{
					stringBuilder.Append(',');
				}
				stringBuilder.Append(value.ToString(CultureInfo.InvariantCulture));
			}
			return stringBuilder.ToString();
		}
	}

	private const string Command = "SCHEDULER";

	private const string ConfigFileName = "BotScheduler.json";

	private const string DefaultLanguage = "en-EN";

	private const string LocalizationDirectoryName = "Localization";

	private static readonly TimeSpan CatchUpLookback = TimeSpan.FromDays(32);

	private readonly SemaphoreSlim StorageSemaphore = new SemaphoreSlim(1, 1);

	private readonly Dictionary<string, ScheduleEntry> Schedules = new Dictionary<string, ScheduleEntry>(StringComparer.OrdinalIgnoreCase);

	private readonly string StorageFilePath = Path.Combine(Path.GetDirectoryName(typeof(BotSchedulerPlugin).Assembly.Location) ?? AppContext.BaseDirectory, "BotScheduler.json");

	private readonly Timer Timer;

	public string Name => "BotSchedulerPlugin";

	public Version Version => typeof(BotSchedulerPlugin).Assembly.GetName().Version ?? throw new InvalidOperationException("Version");

	public BotSchedulerPlugin()
	{
		Timer = new Timer(OnTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
	}

	public async Task OnLoaded(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
        await LoadSchedules().ConfigureAwait(continueOnCapturedContext: false);
		Timer.Change(TimeSpan.FromSeconds(15L), TimeSpan.FromMinutes(1L));
		ASF.ArchiLogger.LogGenericInfo(Name + " loaded with " + Schedules.Count.ToString(CultureInfo.InvariantCulture) + " schedule(s).", "OnLoaded");
	}

	public async Task<string?> OnBotCommand(Bot bot, EBotUserAccess access, string message, string[] args, ulong steamID = 0uL, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined<EBotUserAccess>(access))
		{
			throw new InvalidEnumArgumentException("access", (int)access, typeof(EBotUserAccess));
		}
		ArgumentNullException.ThrowIfNull(bot, "bot");
		ArgumentException.ThrowIfNullOrEmpty(message, "message");
		ArgumentNullException.ThrowIfNull(args, "args");
		if (args.Length == 0 || !args[0].Equals("SCHEDULER", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}
		if (access < EBotUserAccess.Master)
		{
			return bot.Commands.FormatBotResponse(Text("AccessDenied"));
		}
		List<string> tokens = Tokenize(message);
		if (tokens.Count < 2)
		{
			return bot.Commands.FormatBotResponse(GetUsage());
		}
		string first = tokens[1];
		if (first.Equals("LIST", StringComparison.OrdinalIgnoreCase))
		{
			return bot.Commands.FormatBotResponse(GetScheduleList());
		}
		if (tokens.Count < 3)
		{
			return bot.Commands.FormatBotResponse(GetUsage());
		}
		string scheduleName = first;
		string action = tokens[2].ToUpperInvariant();
		if (1 == 0)
		{
		}
		string result;
		switch (action)
		{
		case "NEW":
			result = await CreateSchedule(bot, scheduleName, tokens).ConfigureAwait(continueOnCapturedContext: false);
			break;
		case "DELETE":
			result = await DeleteSchedule(bot, scheduleName).ConfigureAwait(continueOnCapturedContext: false);
			break;
		case "SHOW":
		case "STATUS":
			result = bot.Commands.FormatBotResponse(GetScheduleDetails(scheduleName));
			break;
		case "EDIT":
		case "SET":
			result = await EditSchedule(bot, scheduleName, tokens).ConfigureAwait(continueOnCapturedContext: false);
			break;
		case "ENABLE":
		case "START":
			result = await SetScheduleEnabled(bot, scheduleName, enabled: true).ConfigureAwait(continueOnCapturedContext: false);
			break;
		case "DISABLE":
		case "STOP":
			result = await SetScheduleEnabled(bot, scheduleName, enabled: false).ConfigureAwait(continueOnCapturedContext: false);
			break;
		case "RUNSTART":
			result = await RunScheduleAction(bot, scheduleName, ScheduleAction.Start).ConfigureAwait(continueOnCapturedContext: false);
			break;
		case "RUNSTOP":
			result = await RunScheduleAction(bot, scheduleName, ScheduleAction.Stop).ConfigureAwait(continueOnCapturedContext: false);
			break;
		default:
			result = bot.Commands.FormatBotResponse(GetUsage());
			break;
		}
		if (1 == 0)
		{
		}
		return result;
	}

	private static string GetUsage()
	{
		return Text("Usage");
	}

	private static List<string> Tokenize(string message)
	{
		return (from match in CommandTokenRegex().Matches(message)
			select match.Groups["quoted"].Success ? match.Groups["quoted"].Value.Replace("\\\"", "\"", StringComparison.Ordinal) : match.Groups["bare"].Value).ToList();
	}

	[GeneratedRegex("\"(?<quoted>(?:\\\\.|[^\"])*)\"|(?<bare>\\S+)", RegexOptions.CultureInvariant)]
	private static partial Regex CommandTokenRegex();

	private async Task<string> CreateSchedule(Bot bot, string scheduleName, IReadOnlyList<string> tokens)
	{
		if (tokens.Count < 6)
		{
			return bot.Commands.FormatBotResponse(Text("MissingNewArguments"));
		}
		if (!CronSchedule.TryParse(tokens[3], out CronSchedule startCron, out string startError))
		{
			return bot.Commands.FormatBotResponse(Text("InvalidStartCron", startError ?? ""));
		}
		if (!CronSchedule.TryParse(tokens[4], out CronSchedule stopCron, out string stopError))
		{
			return bot.Commands.FormatBotResponse(Text("InvalidStopCron", stopError ?? ""));
		}
		string botNames = string.Join(",", tokens.Skip(5)).Trim();
		if (string.IsNullOrWhiteSpace(botNames))
		{
			return bot.Commands.FormatBotResponse(Text("MissingBots"));
		}
		await StorageSemaphore.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			Schedules[scheduleName] = new ScheduleEntry
			{
				Name = scheduleName,
				StartCron = tokens[3],
				StopCron = tokens[4],
				BotNames = botNames,
				Enabled = true
			};
			SaveSchedules();
		}
		finally
		{
			StorageSemaphore.Release();
		}
		return bot.Commands.FormatBotResponse(Text("ScheduleCreated", scheduleName, startCron, stopCron, botNames));
	}

	private async Task<string> DeleteSchedule(Bot bot, string scheduleName)
	{
		await StorageSemaphore.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (!Schedules.Remove(scheduleName))
			{
				return bot.Commands.FormatBotResponse(Text("ScheduleNotFound", scheduleName));
			}
			SaveSchedules();
		}
		finally
		{
			StorageSemaphore.Release();
		}
		return bot.Commands.FormatBotResponse(Text("ScheduleDeleted", scheduleName));
	}

	private async Task<string> EditSchedule(Bot bot, string scheduleName, IReadOnlyList<string> tokens)
	{
		if (tokens.Count < 5)
		{
			return bot.Commands.FormatBotResponse(Text("EditUsage"));
		}
		await StorageSemaphore.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (!Schedules.TryGetValue(scheduleName, out ScheduleEntry schedule))
			{
				return bot.Commands.FormatBotResponse(Text("ScheduleNotFound", scheduleName));
			}
			string field = tokens[3].ToUpperInvariant();
			string value = string.Join(" ", tokens.Skip(4)).Trim();
			CronSchedule schedule2;
			switch (field)
			{
			case "START":
			{
				if (!CronSchedule.TryParse(value, out schedule2, out string startError))
				{
					return bot.Commands.FormatBotResponse(Text("InvalidStartCron", startError ?? ""));
				}
				schedule.StartCron = value;
				break;
			}
			case "STOP":
			{
				if (!CronSchedule.TryParse(value, out schedule2, out string stopError))
				{
					return bot.Commands.FormatBotResponse(Text("InvalidStopCron", stopError ?? ""));
				}
				schedule.StopCron = value;
				break;
			}
			case "BOTS":
				schedule.BotNames = value.Replace(' ', ',');
				break;
			default:
				return bot.Commands.FormatBotResponse(Text("UnknownEditField"));
			}
			SaveSchedules();
		}
		finally
		{
			StorageSemaphore.Release();
		}
		return bot.Commands.FormatBotResponse(Text("ScheduleUpdated", scheduleName));
	}

	private async Task<string> SetScheduleEnabled(Bot bot, string scheduleName, bool enabled)
	{
		await StorageSemaphore.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (!Schedules.TryGetValue(scheduleName, out ScheduleEntry schedule))
			{
				return bot.Commands.FormatBotResponse(Text("ScheduleNotFound", scheduleName));
			}
			schedule.Enabled = enabled;
			SaveSchedules();
		}
		finally
		{
			StorageSemaphore.Release();
		}
		return bot.Commands.FormatBotResponse(Text("ScheduleEnabledChanged", scheduleName, Text(enabled ? "StateActive" : "StatePaused")));
	}

	private async Task<string> RunScheduleAction(Bot bot, string scheduleName, ScheduleAction action)
	{
		await StorageSemaphore.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		ScheduleEntry schedule;
		try
		{
			if (!Schedules.TryGetValue(scheduleName, out schedule))
			{
				return bot.Commands.FormatBotResponse(Text("ScheduleNotFound", scheduleName));
			}
		}
		finally
		{
			StorageSemaphore.Release();
		}
		string response = await ExecuteScheduleAction(bot, schedule, action).ConfigureAwait(continueOnCapturedContext: false);
		return string.IsNullOrEmpty(response) ? bot.Commands.FormatBotResponse(Text("ActionExecuted", action, scheduleName)) : response;
	}

	private string GetScheduleList()
	{
		if (Schedules.Count == 0)
		{
			return Text("NoSchedules");
		}
		return string.Join(Environment.NewLine, from schedule in Schedules.Values.OrderBy((ScheduleEntry schedule) => schedule.Name, StringComparer.OrdinalIgnoreCase)
			select Text("ScheduleListEntry", schedule.Name, Text(schedule.Enabled ? "StateActive" : "StatePaused"), schedule.StartCron, schedule.StopCron, schedule.BotNames));
	}

	private string GetScheduleDetails(string scheduleName)
	{
		if (!Schedules.TryGetValue(scheduleName, out ScheduleEntry value))
		{
			return Text("ScheduleNotFound", scheduleName);
		}
		return Text("ScheduleDetails", value.Name, Text(value.Enabled ? "StateActive" : "StatePaused"), value.StartCron, value.StopCron, value.BotNames);
	}

	private async void OnTimer(object? state = null)
	{
		try
		{
			await CheckSchedules().ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (Exception ex)
		{
			Exception e = ex;
			ASF.ArchiLogger.LogGenericException(e, "OnTimer");
		}
	}

	private async Task CheckSchedules()
	{
		DateTime now = DateTime.Now;
		string fireKey = now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
		List<(ScheduleEntry Schedule, ScheduleAction Action)> dueActions = new List<(ScheduleEntry, ScheduleAction)>();
		await StorageSemaphore.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			foreach (ScheduleEntry schedule in Schedules.Values.Where((ScheduleEntry scheduleEntry) => scheduleEntry.Enabled))
			{
				if (!CronSchedule.TryParse(schedule.StartCron, out CronSchedule startCron, out string error) || startCron == null || !CronSchedule.TryParse(schedule.StopCron, out CronSchedule stopCron, out error) || stopCron == null)
				{
					continue;
				}
				if (stopCron.IsMatch(now) && schedule.LastStopFireKey != fireKey)
				{
					schedule.LastStopFireKey = fireKey;
					dueActions.Add((schedule, ScheduleAction.Stop));
					continue;
				}
				if (startCron.IsMatch(now) && schedule.LastStartFireKey != fireKey)
				{
					schedule.LastStartFireKey = fireKey;
					dueActions.Add((schedule, ScheduleAction.Start));
					continue;
				}
				DateTime? lastStart = FindLastMatch(startCron, now, CatchUpLookback);
				DateTime? lastStop = FindLastMatch(stopCron, now, CatchUpLookback);
				if (lastStart.HasValue && (!lastStop.HasValue || lastStart.Value > lastStop.Value))
				{
					string lastStartFireKey = GetFireKey(lastStart.Value);
					if (schedule.LastStartFireKey != lastStartFireKey)
					{
						schedule.LastStartFireKey = lastStartFireKey;
						dueActions.Add((schedule, ScheduleAction.Start));
					}
				}
				else if (lastStop.HasValue)
				{
					schedule.LastStopFireKey = GetFireKey(lastStop.Value);
				}
				startCron = null;
				stopCron = null;
			}
			if (dueActions.Count > 0)
			{
				SaveSchedules();
			}
		}
		finally
		{
			StorageSemaphore.Release();
		}
		Bot executorBot = Bot.BotsReadOnly?.Values.FirstOrDefault();
		if (executorBot == null)
		{
			return;
		}
		foreach (var (schedule2, action) in dueActions)
		{
			await ExecuteScheduleAction(executorBot, schedule2, action).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private static DateTime? FindLastMatch(CronSchedule schedule, DateTime now, TimeSpan lookback)
	{
		DateTime dateTime = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
		DateTime dateTime2 = dateTime.Subtract(lookback);
		while (dateTime >= dateTime2)
		{
			if (schedule.IsMatch(dateTime))
			{
				return dateTime;
			}
			dateTime = dateTime.AddMinutes(-1.0);
		}
		return null;
	}

	private static string GetFireKey(DateTime dateTime)
	{
		return dateTime.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
	}

	private static async Task<string?> ExecuteScheduleAction(Bot executorBot, ScheduleEntry schedule, ScheduleAction action)
	{
		bool enabled = action == ScheduleAction.Start;
		string normalizedBotNames = NormalizeBotNames(schedule.BotNames);
		SetConfiguredBotsEnabled(normalizedBotNames, enabled);
		string asfCommand = (enabled ? ("START " + normalizedBotNames) : ("STOP " + normalizedBotNames));
		ASF.ArchiLogger.LogGenericInfo("BotScheduler '" + schedule.Name + "' executes: " + asfCommand, "ExecuteScheduleAction");
		return await executorBot.Commands.Response(EBotUserAccess.Master, asfCommand, 0uL).ConfigureAwait(continueOnCapturedContext: false);
	}

	private static void SetConfiguredBotsEnabled(string botNames, bool enabled)
	{
		HashSet<Bot> bots = Bot.GetBots(botNames);
		if (bots == null || bots.Count == 0)
		{
			ASF.ArchiLogger.LogGenericWarning("BotScheduler could not find configured bot target(s): " + botNames, "SetConfiguredBotsEnabled");
			return;
		}
		foreach (Bot item in bots)
		{
			SetBotConfigEnabled(item.BotName, enabled);
		}
	}

	private static string NormalizeBotNames(string botNames)
	{
		string[] array = botNames.Split(SharedInfo.ListElementSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		List<string> list = new List<string>();
		string[] array2 = array;
		foreach (string botName in array2)
		{
			list.Add(NormalizeBotName(botName));
		}
		return string.Join(",", list);
	}

	private static string NormalizeBotName(string botName)
	{
		bool flag;
		switch (botName.ToUpperInvariant())
		{
		case "@ALL":
		case "@FARMING":
		case "@IDLE":
		case "@OFFLINE":
		case "@ONLINE":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		return flag ? botName : botName.TrimStart('@');
	}

	private static void SetBotConfigEnabled(string botName, bool enabled)
	{
		string text = Path.Combine("config", botName + ".json");
		if (!File.Exists(text))
		{
			ASF.ArchiLogger.LogGenericWarning("BotScheduler could not find bot config: " + text, "SetBotConfigEnabled");
			return;
		}
		string text2 = File.ReadAllText(text);
		string text3 = (enabled ? "true" : "false");
		Match match = JsonBoolPropertyRegex("Enabled").Match(text2);
		if (match.Success)
		{
			Group obj = match.Groups["value"];
			text2 = text2.Remove(obj.Index, obj.Length).Insert(obj.Index, text3);
		}
		else
		{
			int num = text2.IndexOf('{');
			if (num < 0)
			{
				ASF.ArchiLogger.LogGenericWarning("BotScheduler could not update invalid bot config: " + text, "SetBotConfigEnabled");
				return;
			}
			text2 = text2.Insert(checked(num + 1), Environment.NewLine + "\t\"Enabled\": " + text3 + ",");
		}
		byte[] bytes = Encoding.UTF8.GetBytes(text2);
		using FileStream fileStream = File.Open(text, FileMode.Create, FileAccess.Write, FileShare.Read);
		fileStream.Write(bytes, 0, bytes.Length);
		ASF.ArchiLogger.LogGenericInfo("BotScheduler set '" + botName + "' Enabled=" + text3, "SetBotConfigEnabled");
	}

	private Task LoadSchedules()
	{
		StorageSemaphore.Wait();
		try
		{
			Schedules.Clear();
			if (!File.Exists(StorageFilePath))
			{
				return Task.CompletedTask;
			}
			string text = File.ReadAllText(StorageFilePath);
			if (string.IsNullOrWhiteSpace(text))
			{
				return Task.CompletedTask;
			}
			foreach (Match item in JsonObjectRegex().Matches(text))
			{
				string value = item.Groups["body"].Value;
				ScheduleEntry scheduleEntry = new ScheduleEntry
				{
					Name = GetJsonString(value, "Name"),
					StartCron = GetJsonString(value, "StartCron"),
					StopCron = GetJsonString(value, "StopCron"),
					BotNames = GetJsonString(value, "BotNames"),
					Enabled = GetJsonBool(value, "Enabled", defaultValue: true),
					LastStartFireKey = GetJsonNullableString(value, "LastStartFireKey"),
					LastStopFireKey = GetJsonNullableString(value, "LastStopFireKey")
				};
				if (!string.IsNullOrWhiteSpace(scheduleEntry.Name))
				{
					Schedules[scheduleEntry.Name] = scheduleEntry;
				}
			}
			return Task.CompletedTask;
		}
		finally
		{
			StorageSemaphore.Release();
		}
	}

	private void SaveSchedules()
	{
		List<ScheduleEntry> list = new List<ScheduleEntry>(Schedules.Values);
		list.Sort(CompareScheduleEntriesByName);
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("[");
		checked
		{
			for (int i = 0; i < list.Count; i++)
			{
				ScheduleEntry scheduleEntry = list[i];
				stringBuilder.AppendLine("  {");
				stringBuilder.Append("    \"Name\": \"");
				stringBuilder.Append(EscapeJsonString(scheduleEntry.Name));
				stringBuilder.AppendLine("\",");
				stringBuilder.Append("    \"StartCron\": \"");
				stringBuilder.Append(EscapeJsonString(scheduleEntry.StartCron));
				stringBuilder.AppendLine("\",");
				stringBuilder.Append("    \"StopCron\": \"");
				stringBuilder.Append(EscapeJsonString(scheduleEntry.StopCron));
				stringBuilder.AppendLine("\",");
				stringBuilder.Append("    \"BotNames\": \"");
				stringBuilder.Append(EscapeJsonString(scheduleEntry.BotNames));
				stringBuilder.AppendLine("\",");
				stringBuilder.Append("    \"Enabled\": ");
				stringBuilder.Append(scheduleEntry.Enabled ? "true" : "false");
				stringBuilder.AppendLine(",");
				AppendNullableJsonString(stringBuilder, "LastStartFireKey", scheduleEntry.LastStartFireKey, trailingComma: true);
				AppendNullableJsonString(stringBuilder, "LastStopFireKey", scheduleEntry.LastStopFireKey, trailingComma: false);
				stringBuilder.Append("  }");
				if (i < list.Count - 1)
				{
					stringBuilder.Append(',');
				}
				stringBuilder.AppendLine();
			}
			stringBuilder.AppendLine("]");
			byte[] bytes = Encoding.UTF8.GetBytes(stringBuilder.ToString());
			using FileStream fileStream = File.Open(StorageFilePath, FileMode.Create, FileAccess.Write, FileShare.Read);
			fileStream.Write(bytes, 0, bytes.Length);
		}
	}

	private static int CompareScheduleEntriesByName(ScheduleEntry left, ScheduleEntry right)
	{
		return string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
	}

	private static string GetJsonString(string objectBody, string propertyName)
	{
		return GetJsonNullableString(objectBody, propertyName) ?? "";
	}

	private static string? GetJsonNullableString(string objectBody, string propertyName)
	{
		Match match = JsonStringPropertyRegex(propertyName).Match(objectBody);
		return match.Success ? UnescapeJsonString(match.Groups["value"].Value) : null;
	}

	private static bool GetJsonBool(string objectBody, string propertyName, bool defaultValue)
	{
		Match match = JsonBoolPropertyRegex(propertyName).Match(objectBody);
		return match.Success ? match.Groups["value"].Value.Equals("true", StringComparison.OrdinalIgnoreCase) : defaultValue;
	}

	private static string EscapeJsonString(string value)
	{
		return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
	}

	private static string UnescapeJsonString(string value)
	{
		return value.Replace("\\n", Environment.NewLine).Replace("\\\"", "\"").Replace("\\\\", "\\");
	}

	private static void AppendNullableJsonString(StringBuilder builder, string propertyName, string? value, bool trailingComma)
	{
		builder.Append("    \"");
		builder.Append(propertyName);
		builder.Append("\": ");
		if (value == null)
		{
			builder.Append("null");
		}
		else
		{
			builder.Append('"');
			builder.Append(EscapeJsonString(value));
			builder.Append('"');
		}
		if (trailingComma)
		{
			builder.Append(',');
		}
		builder.AppendLine();
	}

	[GeneratedRegex("\\{(?<body>.*?)\\}", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
	private static partial Regex JsonObjectRegex();

	private static string Text(string key, params object[] args)
	{
		string text = (Localization.Texts.TryGetValue(key, out string value) ? value : key);
		return (args.Length != 0) ? string.Format(CultureInfo.CurrentCulture, text, args) : text;
	}

	private static Regex JsonStringPropertyRegex(string propertyName)
	{
		return new Regex("\"" + Regex.Escape(propertyName) + "\"\\s*:\\s*\"(?<value>(?:\\\\.|[^\"\\\\])*)\"", RegexOptions.CultureInvariant);
	}

	private static Regex JsonBoolPropertyRegex(string propertyName)
	{
		return new Regex("\"" + Regex.Escape(propertyName) + "\"\\s*:\\s*(?<value>true|false)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
	}

	private static Regex JsonKeyValueRegex()
	{
		return new Regex("\"(?<key>(?:\\\\.|[^\"\\\\])*)\"\\s*:\\s*\"(?<value>(?:\\\\.|[^\"\\\\])*)\"", RegexOptions.CultureInvariant);
	}
}


