export const SubscriptionFactory = {
  createDefault: (defaults = {}) => ({
    Name: '',
    IsEnabled: true,
    IsVirtual: false,
    Search: {
      Criteria: [{ Fields: ['Title', 'Topic'], Query: '', IsExclude: false }],
      MinDurationMinutes: defaults.SearchSettings?.MinDurationMinutes || null,
      MaxDurationMinutes: defaults.SearchSettings?.MaxDurationMinutes || null,
      MinBroadcastDate: null,
      MaxBroadcastDate: null,
      BroadcastWeekdays: []
    },
    Download: {
      DownloadPath: '',
      UseStreamingUrlFiles: defaults.DownloadSettings?.UseStreamingUrlFiles || false,
      AlwaysCreateSubfolder: defaults.DownloadSettings?.AlwaysCreateSubfolder || false,
      MinHeight: defaults.DownloadSettings?.MinHeight ?? null,
      MaxHeight: defaults.DownloadSettings?.MaxHeight ?? null,
      SelectionOrder: defaults.DownloadSettings?.SelectionOrder || 'HighestToLowest',
      StrictResolution: defaults.DownloadSettings?.StrictResolution || false,
      SkipVideoQualityProbing: defaults.DownloadSettings?.SkipVideoQualityProbing ?? true,
      EnhancedDuplicateDetection: defaults.DownloadSettings?.EnhancedDuplicateDetection || false,
      DownloadFullVideoForSecondaryAudio: defaults.DownloadSettings?.DownloadFullVideoForSecondaryAudio || false,
      SelectedAudioLanguages: [],
      SearchArteLanguages: defaults.DownloadSettings?.SearchArteLanguages ?? true,
      SearchArdVersions: defaults.DownloadSettings?.SearchArdVersions ?? true,
      SubtitleLanguages: defaults.DownloadSettings?.SubtitleLanguages || 'GermanAndAudio'
    },
    Series: {
      EnforceSeriesParsing: defaults.SeriesSettings?.EnforceSeriesParsing || false,
      TreatNonEpisodesAsExtras: defaults.SeriesSettings?.TreatNonEpisodesAsExtras || false,
      SaveTrailers: defaults.SeriesSettings?.SaveTrailers ?? true,
      SaveInterviews: defaults.SeriesSettings?.SaveInterviews ?? true,
      SaveGenericExtras: defaults.SeriesSettings?.SaveGenericExtras ?? true,
      SaveExtrasAsStrm: defaults.SeriesSettings?.SaveExtrasAsStrm || false
    },
    Metadata: {
      OriginalLanguage: defaults.MetadataSettings?.OriginalLanguage || '',
      CreateNfo: defaults.MetadataSettings?.CreateNfo || false,
      AppendDateToTitle: defaults.MetadataSettings?.AppendDateToTitle || false,
      KeepOriginalTitle: defaults.MetadataSettings?.KeepOriginalTitle || false,
      AppendTimeToTitle: defaults.MetadataSettings?.AppendTimeToTitle || false,
      TitleRemovals: '',
      ThreeDigitEpisodeNumbers: false,
      FileNameSuffix: ''
    },
    Accessibility: {
      AllowAudioDescription: defaults.AccessibilitySettings?.AllowAudioDescription || false,
      AllowSignLanguage: defaults.AccessibilitySettings?.AllowSignLanguage || false,
      AllowClearLanguage: defaults.AccessibilitySettings?.AllowClearLanguage || false
    }
  })
};
