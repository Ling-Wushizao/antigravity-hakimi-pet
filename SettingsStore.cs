using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace HakimiPet
{
    public class PetSettings
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public bool HasSavedPosition { get; set; }
        public double Scale { get; set; }
        public bool Topmost { get; set; }
        public bool ShowBubble { get; set; }
        public bool AllowPatrol { get; set; }
        public bool HideWhenOffline { get; set; }
        public bool ExitWithAntigravity { get; set; }
        public bool PauseOnFullscreen { get; set; }
        public bool PeekOnWork { get; set; }
        public int Affection { get; set; }
        public int TotalSnacksFed { get; set; }
        public string LastGreetingPeriod { get; set; }

        public PetSettings()
        {
            Left = -1;
            Top = -1;
            HasSavedPosition = false;
            Scale = 1.0;
            Topmost = true;
            ShowBubble = true;
            AllowPatrol = true;
            HideWhenOffline = false;
            ExitWithAntigravity = true;
            PauseOnFullscreen = true;
            PeekOnWork = true;
            Affection = 10;
            TotalSnacksFed = 0;
            LastGreetingPeriod = "";
        }

        private static string GetSettingsPath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(baseDir, "settings.json");
        }

        public static PetSettings Load()
        {
            try
            {
                string path = GetSettingsPath();
                if (!File.Exists(path)) return new PetSettings();
                string json = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                PetSettings loaded = ser.Deserialize<PetSettings>(json);
                if (loaded == null) return new PetSettings();
                if (loaded.Scale < 0.6 || loaded.Scale > 1.6) loaded.Scale = 1.0;
                if (loaded.Affection < 0) loaded.Affection = 10;
                return loaded;
            }
            catch
            {
                return new PetSettings();
            }
        }

        public void Save()
        {
            try
            {
                string path = GetSettingsPath();
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(this);
                File.WriteAllText(path, json, Encoding.UTF8);
            }
            catch
            {
            }
        }
    }
}
