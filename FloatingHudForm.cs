using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VelocityHub
{
	public class FloatingHudForm : Form
	{
		private static readonly object s_FormsLock = new object();
		public static FloatingHudForm Current { get; private set; }

		internal VelocityHubIndicator _indicator;
		private System.Windows.Forms.Timer _updateTimer;
		private ContextMenuStrip _contextMenu;
		private int _lastWidth = -1;
		private int _healthTickCounter;
		private int _lastHeight = -1;
		private RectangleF _closeButtonRect;
		private bool _isHoveringClose;

		[DllImport("user32.dll")]
		private static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

		[DllImport("user32.dll")]
		private static extern bool ReleaseCapture();

		private const int WM_NCLBUTTONDOWN = 0xA1;
		private const int HTCAPTION = 0x2;

		public static void CloseAllFormsForIndicator(VelocityHubIndicator indicator)
		{
			lock (s_FormsLock)
			{
				if (Current != null && (indicator == null || Current._indicator == indicator || Current.IsDisposed))
				{
					try { Current.ForceClose(); } catch { }
					Current = null;
				}
			}
		}

		public static void CloseAllForms()
		{
			lock (s_FormsLock)
			{
				if (Current != null)
				{
					try { Current.ForceClose(); } catch { }
					Current = null;
				}
			}
		}

		public void SetIndicator(VelocityHubIndicator indicator)
		{
			if (indicator == null) return;
			if (!ReferenceEquals(_indicator, indicator))
			{
				try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "VelocityHub_Debug.log"), $"{DateTime.Now:HH:mm:ss.fff} [TAPE] HUD rebind i{_indicator?.InstanceId} -> i{indicator.InstanceId}\n"); } catch { }
			}
			_indicator = indicator;
			if (IsHandleCreated && !IsDisposed)
			{
				try
				{
					BeginInvoke(new Action(() =>
					{
						TopMost = _indicator.FloatingHudTopMost;
						Color bg = _indicator.HudBgColor;
						BackColor = Color.FromArgb(255, bg.R, bg.G, bg.B);
						Opacity = Math.Min(1.0, Math.Max(0.2, _indicator.HudOpacity / 100.0));
						UpdateSize();
						Invalidate();
					}));
				}
				catch { }
			}
		}

		public FloatingHudForm(VelocityHubIndicator indicator)
		{
			_indicator = indicator ?? throw new ArgumentNullException(nameof(indicator));

			lock (s_FormsLock)
			{
				if (Current != null && !Current.IsDisposed && Current != this)
				{
					try { Current.ForceClose(); } catch { }
				}
				Current = this;
			}

			try
			{
				SetStyle(ControlStyles.AllPaintingInWmPaint |
						 ControlStyles.UserPaint |
						 ControlStyles.OptimizedDoubleBuffer |
						 ControlStyles.ResizeRedraw, true);
				UpdateStyles();

				FormBorderStyle = FormBorderStyle.None;
				ShowInTaskbar = false;
				TopMost = _indicator.FloatingHudTopMost;
				StartPosition = FormStartPosition.Manual;

				// Form BackColor MUST be solid RGB (alpha == 255) in WinForms
				Color bg = _indicator.HudBgColor;
				BackColor = Color.FromArgb(255, bg.R, bg.G, bg.B);

				Opacity = Math.Min(1.0, Math.Max(0.2, _indicator.HudOpacity / 100.0));
				Text = "VelocityHubSG - Floating HUD";

				InitContextMenu();
				UpdateSize();
				InitPosition();

				_updateTimer = new System.Windows.Forms.Timer();
				_updateTimer.Interval = 50; // ~20 FPS
				_updateTimer.Tick += (s, e) =>
				{
					if (_indicator == null || IsDisposed) return;
					// SPEC-013: mantenimiento de salud solo cada ~2 s (antes cada 50 ms).
					if (++_healthTickCounter >= 40)
					{
						_healthTickCounter = 0;
						_indicator.EnsureIndicatorHealthy();
					}
					UpdateSize();
					Opacity = Math.Min(1.0, Math.Max(0.2, _indicator.HudOpacity / 100.0));
					Invalidate();
				};
				_updateTimer.Start();
			}
			catch (Exception ex)
			{
				LogDebug($"FloatingHudForm constructor error: {ex}");
			}
		}

		private void InitContextMenu()
		{
			_contextMenu = new ContextMenuStrip();

			var topMostItem = new ToolStripMenuItem("Siempre visible (TopMost)")
			{
				Checked = _indicator.FloatingHudTopMost,
				CheckOnClick = true
			};
			topMostItem.CheckedChanged += (s, e) =>
			{
				TopMost = topMostItem.Checked;
				_indicator.FloatingHudTopMost = topMostItem.Checked;
			};
			_contextMenu.Items.Add(topMostItem);

			var centerItem = new ToolStripMenuItem("Centrar en pantalla");
			centerItem.Click += (s, e) =>
			{
				try
				{
					var screen = Screen.FromControl(this);
					var area = screen.WorkingArea;
					Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
					_indicator.FloatingHudX = Location.X;
					_indicator.FloatingHudY = Location.Y;
				}
				catch (Exception ex)
				{
					LogDebug($"Center error: {ex}");
				}
			};
			_contextMenu.Items.Add(centerItem);

			_contextMenu.Items.Add(new ToolStripSeparator());

			var closeItem = new ToolStripMenuItem("Cerrar HUD flotante");
			closeItem.Click += (s, e) =>
			{
				_indicator.FloatingHud = false;
				ForceClose();
			};
			_contextMenu.Items.Add(closeItem);

			ContextMenuStrip = _contextMenu;
		}

		public void UpdateTopMost(bool topMost)
		{
			if (InvokeRequired)
			{
				BeginInvoke(new Action(() => UpdateTopMost(topMost)));
				return;
			}
			TopMost = topMost;
		}

		private void UpdateSize()
		{
			try
			{
				float scale = (float)_indicator.HudScale;
				float footerHeight = 28f * scale;
				int w = (int)Math.Ceiling(_indicator.HudWidth * scale);
				int h = (int)Math.Ceiling((_indicator.ShowOptionsRow ? (_indicator.HudHeight * scale) : (_indicator.HudHeight / 2f * scale)) + footerHeight);

				w = Math.Max(120, w);
				h = Math.Max(50, h);

				float btnSize = 22f * scale;
				_closeButtonRect = new RectangleF(w - 26f * scale, 4f * scale, btnSize, btnSize);

				if (w != _lastWidth || h != _lastHeight)
				{
					_lastWidth = w;
					_lastHeight = h;
					ClientSize = new Size(w, h);

					try
					{
						using (GraphicsPath path = _indicator.CreateRoundedRectPath(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), (int)(8f * scale)))
						{
							Region = new Region(path);
						}
					}
					catch
					{
					}
				}
			}
			catch (Exception ex)
			{
				LogDebug($"UpdateSize error: {ex}");
			}
		}

		private void InitPosition()
		{
			try
			{
				bool validPos = false;
				if (_indicator.FloatingHudX >= 0 && _indicator.FloatingHudY >= 0)
				{
					Point p = new Point(_indicator.FloatingHudX, _indicator.FloatingHudY);
					foreach (var s in Screen.AllScreens)
					{
						if (s.WorkingArea.Contains(p))
						{
							validPos = true;
							break;
						}
					}
				}

				if (validPos)
				{
					Location = new Point(_indicator.FloatingHudX, _indicator.FloatingHudY);
				}
				else
				{
					Screen targetScreen = null;
					try
					{
						if (_indicator.CurrentChart?.MainWindow != null && !_indicator.CurrentChart.MainWindow.ClientRectangle.IsEmpty)
						{
							var rect = _indicator.CurrentChart.MainWindow.ClientRectangle;
							targetScreen = Screen.FromPoint(new Point(rect.Left + 50, rect.Top + 50));
						}
					}
					catch
					{
					}

					if (targetScreen == null)
					{
						targetScreen = Screen.PrimaryScreen ?? (Screen.AllScreens.Length > 0 ? Screen.AllScreens[0] : null);
					}

					if (targetScreen != null)
					{
						var area = targetScreen.WorkingArea;
						Location = new Point(area.Right - Width - 50, area.Top + 80);
					}
					else
					{
						Location = new Point(200, 200);
					}
					_indicator.FloatingHudX = Location.X;
					_indicator.FloatingHudY = Location.Y;
				}
			}
			catch (Exception ex)
			{
				LogDebug($"InitPosition error: {ex}");
				Location = new Point(200, 200);
			}
		}

		protected override void OnMouseMove(MouseEventArgs e)
		{
			base.OnMouseMove(e);
			bool hovering = _closeButtonRect.Contains(e.Location);
			if (hovering != _isHoveringClose)
			{
				_isHoveringClose = hovering;
				Invalidate();
			}
		}

		protected override void OnMouseDown(MouseEventArgs e)
		{
			base.OnMouseDown(e);
			if (e.Button == MouseButtons.Left)
			{
				// Check close button click
				if (_closeButtonRect.Contains(e.Location))
				{
					_indicator.FloatingHud = false;
					ForceClose();
					return;
				}

				try
				{
					if (_indicator != null)
					{
						_indicator._isDraggingHud = true;
					}
					Invalidate();
					Update();

					ReleaseCapture();
					SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);

					if (_indicator != null)
					{
						_indicator.FloatingHudX = Location.X;
						_indicator.FloatingHudY = Location.Y;
					}
				}
				catch
				{
				}
				finally
				{
					if (_indicator != null)
					{
						_indicator._isDraggingHud = false;
					}
					if (!IsDisposed)
					{
						Invalidate();
					}
				}
			}
		}

		protected override void OnPaint(PaintEventArgs e)
		{
			base.OnPaint(e);
			if (_indicator == null || IsDisposed) return;

			try
			{
				e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
				e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

				_indicator.PaintHudFloating(e.Graphics, ClientRectangle);

				// Draw subtle close 'x' icon in top-right
				DrawCloseButton(e.Graphics);
			}
			catch (Exception ex)
			{
				LogDebug($"OnPaint error: {ex}");
			}
		}

		private void DrawCloseButton(Graphics g)
		{
			try
			{
				float scale = (float)_indicator.HudScale;
				float x = _closeButtonRect.X;
				float y = _closeButtonRect.Y;
				float size = _closeButtonRect.Width;

				Color xColor = _isHoveringClose ? Color.FromArgb(240, 255, 80, 80) : Color.FromArgb(140, 160, 160, 160);
				using (Pen pen = new Pen(xColor, Math.Max(1.5f, 2.0f * scale)))
				{
					float pad = 4.5f * scale;
					g.DrawLine(pen, x + pad, y + pad, x + size - pad, y + size - pad);
					g.DrawLine(pen, x + size - pad, y + pad, x + pad, y + size - pad);
				}
			}
			catch
			{
			}
		}

		public void ForceClose()
		{
			if (IsDisposed) return;

			if (InvokeRequired)
			{
				try
				{
					BeginInvoke(new Action(ForceClose));
				}
				catch
				{
				}
				return;
			}

			try
			{
				if (_updateTimer != null)
				{
					_updateTimer.Stop();
					_updateTimer.Dispose();
					_updateTimer = null;
				}

				Close();
				Dispose();
			}
			catch
			{
			}
		}

		protected override void OnFormClosing(FormClosingEventArgs e)
		{
			try
			{
				if (_indicator != null)
				{
					_indicator.FloatingHudX = Location.X;
					_indicator.FloatingHudY = Location.Y;
				}

				if (_updateTimer != null)
				{
					_updateTimer.Stop();
					_updateTimer.Dispose();
					_updateTimer = null;
				}
			}
			catch
			{
			}

			base.OnFormClosing(e);
		}

		protected override void OnFormClosed(FormClosedEventArgs e)
		{
			lock (s_FormsLock)
			{
				if (Current == this)
				{
					Current = null;
				}
			}
			base.OnFormClosed(e);
		}

		private static void LogDebug(string msg)
		{
			try
			{
				File.AppendAllText(Path.Combine(Path.GetTempPath(), "VelocityHub_Debug.log"), $"{DateTime.Now}: {msg}\n");
			}
			catch
			{
			}
		}
	}
}
