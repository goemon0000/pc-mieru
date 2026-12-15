using System.Text;
using PcMieru.I18nExport;

// The command line of the translation tooling; the work is in I18nCli.cs (see there for the commands).
Console.OutputEncoding = new UTF8Encoding(false);
return I18nCli.Run(args, Console.Out, Console.Error);
