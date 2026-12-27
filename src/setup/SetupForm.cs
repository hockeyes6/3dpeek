using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

/// <summary>One page: install, then how to use it.</summary>
sealed class SetupForm : Form
{
    readonly Label text = new Label();
    readonly Button go = new Button(), close = new Button();
    bool done;

    public SetupForm(bool update)
    {
        Text = "3DPeek Setup  " + typeof(SetupForm).Assembly.GetName().Version.ToString(3);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Segoe UI", 9.75f);
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(500, 300);

        Controls.Add(new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(30, 24, 32, 32) });
        Label title = new Label { Text = "3DPeek", Font = new Font("Segoe UI Semibold", 18f), Bounds = new Rectangle(72, 20, 390, 40) };
        text.Bounds = new Rectangle(30, 68, 440, 170);
        text.Text = "See STL and 3MF files in the preview pane, and flip through a folder with the arrow keys.\n\n"
            + "Installs just for you, without administrator rights. It takes the place of any other STL or 3MF preview; removing 3DPeek brings that back. Your default apps don't change.";
        go.Text = update ? "Update" : "Install";
        go.Bounds = new Rectangle(262, 250, 110, 32);
        go.Click += Go;
        close.Text = "Cancel";
        close.Bounds = new Rectangle(380, 250, 90, 32);
        close.Click += delegate { Close(); };
        Controls.AddRange(new Control[] { title, text, go, close });
        AcceptButton = go;
        CancelButton = close;
    }

    void Go(object sender, EventArgs e)
    {
        if (done) { Process.Start(Setup.Viewer); Close(); return; }
        UseWaitCursor = true;
        go.Enabled = close.Enabled = false;
        Update();
        try
        {
            Setup.Install();
            done = true;
            text.Text = "Installed.\n\nIn File Explorer, press Alt+P to show the preview pane, then click an STL or 3MF file. "
                + "Drag to rotate, scroll to zoom, double-click to reset. Other file managers may need to be closed and reopened first.\n\n"
                + "For files you downloaded, Windows may ask first: click Preview anyway. The 3DPeek window in the Start menu doesn't ask.";
            go.Text = "Open 3DPeek";
            close.Text = "Close";
        }
        catch (Exception error) { text.Text = "3DPeek could not be installed.\n\n" + error.Message; go.Text = "Try again"; }
        UseWaitCursor = false;
        go.Enabled = close.Enabled = true;
    }
}
