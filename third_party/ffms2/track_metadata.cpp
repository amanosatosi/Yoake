#include "core/indexing.h"

extern "C" {
#include <libavutil/dict.h>
}

const AVStream *FFMS_Indexer::GetFormatTrack(unsigned int track) const {
    return FormatContext && track < FormatContext->nb_streams
        ? FormatContext->streams[track] : nullptr;
}

namespace {
const char *Metadata(const AVStream *stream, const char *key) {
    const auto *entry = av_dict_get(stream->metadata, key, nullptr, 0);
    return entry ? entry->value : nullptr;
}
}

// Output strings are owned by the indexer and copied before FFMS_DoIndexing2.
FFMS_API(int) Yoake_GetAudioTrackMetadata(FFMS_Indexer *indexer, unsigned int track,
    const char **language, const char **title) {
    *language = nullptr;
    *title = nullptr;
    const auto *stream = indexer ? indexer->GetFormatTrack(track) : nullptr;
    if (!stream || !stream->codecpar || stream->codecpar->codec_type != AVMEDIA_TYPE_AUDIO)
        return 0;
    *language = Metadata(stream, "language_ietf");
    if (!*language) *language = Metadata(stream, "language");
    *title = Metadata(stream, "title");
    return stream->codecpar->ch_layout.nb_channels;
}
