using System;
using System.IO;
using System.Globalization;
using System.Xml;

namespace SoundDesk
{
    internal sealed class UserPreferences
    {
        readonly string folder;
        readonly string file;

        internal bool Dark { get; private set; }
        internal bool GuideSeen { get; private set; }
        internal bool English { get; private set; }

        internal UserPreferences(string folder)
        {
            this.folder = Path.GetFullPath(folder);
            file = Path.Combine(this.folder, "settings.xml");
            English = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "zh";
            var options = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 8192 };
            try
            {
                var document = new XmlDocument { XmlResolver = null };
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = XmlReader.Create(stream, options)) document.Load(reader);
                var root = document.DocumentElement;
                if (root == null || root.Name != "sounddesk-settings") return;
                Dark = String.Equals(root.GetAttribute("theme"), "dark", StringComparison.OrdinalIgnoreCase);
                // Settings written by the Chinese-only release have no language attribute.
                string language = root.GetAttribute("language");
                if (language == "" || language == "zh-CN") English = false;
                else if (language == "en") English = true;
                bool seen;
                GuideSeen = Boolean.TryParse(root.GetAttribute("guideSeen"), out seen) && seen;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (XmlException) { }
        }

        internal void SetDark(bool value)
        {
            if (Dark != value) Save(value, GuideSeen, English);
        }

        internal void MarkGuideSeen()
        {
            if (!GuideSeen) Save(Dark, true, English);
        }

        internal void SetEnglish(bool value)
        {
            if (English != value || !File.Exists(file)) Save(Dark, GuideSeen, value);
        }

        void Save(bool dark, bool guideSeen, bool english)
        {
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, "settings-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var writer = XmlWriter.Create(temp, new XmlWriterSettings { Indent = true }))
                {
                    writer.WriteStartElement("sounddesk-settings");
                    writer.WriteAttributeString("theme", dark ? "dark" : "light");
                    writer.WriteAttributeString("guideSeen", XmlConvert.ToString(guideSeen));
                    writer.WriteAttributeString("language", english ? "en" : "zh-CN");
                    writer.WriteEndElement();
                }
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
                Dark = dark;
                GuideSeen = guideSeen;
                English = english;
            }
            finally { File.Delete(temp); }
        }
    }
}
