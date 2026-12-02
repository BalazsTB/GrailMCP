using System.Drawing;
using Spectre.Console;

namespace Grail.ServerController
{
      public class Dashboard
      {

            public const string Title = "Grail Server Controller Dashboard";
            public const string DashboardLayoutName = "Top";
            public const string BottomLayoutName = "Bottom";

            public const string ServerStatusPanelName = "ServerStatus";

            public static void Show()
            {
                  var layout = new Layout("Root").SplitRows(new Layout(DashboardLayoutName), new Layout(BottomLayoutName));

                  layout[DashboardLayoutName].Update(
                      new Panel(ServerStatusPanelName)
                          .Header(Title)
                          .BorderColor(Spectre.Console.Color.Yellow));

                  layout[BottomLayoutName].Update(
                      new Panel("Content Section")
                          .Header(BottomLayoutName)
                          .BorderColor(Spectre.Console.Color.Cyan1));

                  var style = new Style(Spectre.Console.Color.Gold3_1, decoration: Decoration.Bold | Decoration.Underline);
                  AnsiConsole.Write(new Text(Title, style).Centered());
                  AnsiConsole.Write(Text.NewLine);
                  AnsiConsole.Write(Text.NewLine);
                  AnsiConsole.Write(layout);

                  AnsiConsole.Status().StartAsync("Starting...", async ctx =>
                                                                  {
                                                                        ctx.Spinner(Spinner.Known.DwarfFortress);
                                                                        ctx.SpinnerStyle(Style.Parse("green"));
                                                                        for (var i = 0; i < 100; i++)
                                                                        {
                                                                              ctx.Status($"Processing {i}%");
                                                                              Thread.Sleep(50);
                                                                        }
                                                                  });

            }

            public static Task ServerStatusSpinnerAsync(Layout layout)
            {
                  return AnsiConsole.Status().StartAsync("Starting...", async ctx =>
                  {
                        ctx.Spinner(Spinner.Known.Dots12);
                        ctx.SpinnerStyle(Style.Parse("green"));
                        while (true)
                        {
                              ctx.Status("Starting...");
                              Thread.Sleep(50);
                              ctx.Status($"Running...");
                              Thread.Sleep(50);
                        }
                  });
            }

      }
}
