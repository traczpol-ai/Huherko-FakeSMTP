<template>
    <!-- Etap 10c (ADR-029): obrazy w iframe z sandbox (bez skryptów i bez dostępu do aplikacji; SVG może zawierać
         skrypty). PDF bez sandbox, bo wbudowana przeglądarka PDF nie działa w ramce z sandbox; serwer wysyła go
         z Content-Type application/pdf i nosniff, więc nie może zostać wyrenderowany jako HTML. -->
    <div v-if="isPreviewable && contentUrl && isPdf" class="messagepartpreview hfillpanel">
        <iframe :src="contentUrl" frameborder="0" class="fill" referrerpolicy="no-referrer" data-preview="pdf" />
    </div>
    <div v-else-if="isPreviewable && contentUrl" class="messagepartpreview hfillpanel">
        <iframe :src="contentUrl" frameborder="0" class="fill" sandbox="" referrerpolicy="no-referrer" />
    </div>
    <div v-else class="fill nodetails centrecontents">
        <div>Not previewable.</div>
    </div>
</template>

<script lang="ts">
    import { Component, Prop, Vue, toNative } from 'vue-facing-decorator';
    import MessageEntitySummary from '../ApiClient/MessageEntitySummary';
    import Message from '../ApiClient/Message';
    import MessagesController from '../ApiClient/MessagesController';

    @Component({})
    class MessagePartPreview extends Vue {
    @Prop({ required: true })
    message!: Message;

    @Prop({ required: true })
    part!: MessageEntitySummary;

    get contentType(): string {
    const header = this.part.headers.find(h => h.name.toLowerCase() === 'content-type');
    return header ? header.value.split(';')[0].trim().toLowerCase() : '';
    }

    get isPdf(): boolean {
    return this.contentType === 'application/pdf';
    }

    get isPreviewable(): boolean {
    // Add more types as needed (e.g., text/html, text/plain, application/pdf)
    return this.contentType.startsWith('image/') || this.contentType === 'application/pdf';
    }

    get contentUrl(): string | null {
    if (!this.isPreviewable) return null;
    return new MessagesController().getPartContent_url(this.message.id, this.part.id, false);
    }
    }

    export default toNative(MessagePartPreview);
</script>
