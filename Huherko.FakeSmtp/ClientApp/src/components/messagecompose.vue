<template>
    <div style="display: flex; flex-direction: column; gap: 12px;">

        <el-form size="small">
            <el-form-item label="From">
                <el-input v-if="fromChoices.length <= 1" v-model="from" />
                <el-select v-if="fromChoices.length > 1" filterable allow-create v-model="from">
                    <el-option v-for="fromChoice in fromChoices"
                               :key="fromChoice"
                               :label="fromChoice"
                               :value="fromChoice" />
                </el-select>
            </el-form-item>
            <el-form-item label="To">
                <el-input v-model="to" />
            </el-form-item>
            <el-form-item label="CC">
                <el-input v-model="cc" />
            </el-form-item>
            <el-form-item>
                <el-checkbox v-model="deliverToAll">Deliver to all recipients</el-checkbox>
            </el-form-item>
            <el-form-item label="BCC" v-if="deliverToAll">
                <el-input v-model="bcc" />
            </el-form-item>


            <el-form-item label="Subject">
                <el-input v-model="subject" />
            </el-form-item>

            <el-form-item label="Attachments">
                <el-upload
                    ref="upload"
                    v-model:file-list="attachments"
                    :auto-upload="false"
                    multiple
                    :on-remove="handleRemove"
                    :on-change="handleChange">
                    <el-button type="primary" size="small">Choose Files</el-button>
                </el-upload>
            </el-form-item>
        </el-form>

        <quillEditor style="height: 50vh" ref="editor" content-type="html" @ready="onEditorReady"></quillEditor>

        <div style="display: flex; justify-content: end;">
            <el-button @click="send" type="primary" :loading="sendInProgress">Send</el-button>
            <el-button @click="close">Cancel</el-button>
        </div>
    </div>
</template>

<script lang="ts">
    import { Component, Vue, Prop, Watch, toNative, Emit } from 'vue-facing-decorator'
    import { QuillEditor } from '@vueup/vue-quill';
    import '@vueup/vue-quill/dist/vue-quill.snow.css'
    import Message from '../ApiClient/Message';
    import MessagesController from '../ApiClient/MessagesController';
    import { ElNotification } from 'element-plus';
    import type { UploadUserFile } from 'element-plus';
    import { replyToAddresses } from './utils/replyAddressing';
    import { replyBodyHtml } from './utils/replyQuote';
    import { keepStylesInEditor } from './utils/editorStyles';

    @Component({ components: { quillEditor: QuillEditor } })
    class MessageCompose extends Vue {

        from = "";
        to = "";
        cc = "";
        bcc = "";
        deliverToAll = false;
        subject = "";
        sendInProgress = false;
        fromChoices: string[] = [];
        attachments: UploadUserFile[] = [];

        @Prop({ default: null })
        replyToMessage: Message | null = null;

        @Prop
        replyAll = false;

        mounted() {
            this.onReplyToMessageChanged();
        }

        onEditorReady(quill: any) {
            keepStylesInEditor(quill.clipboard);
        }

        @Emit("closed")
        async close() {
        }

        handleRemove() {
            // File removal is handled automatically by el-upload
        }

        handleChange() {
            // File change is handled automatically by el-upload
        }

        async send() {
            try {
                this.sendInProgress = true

                const body = (this.$refs.editor as any).getHTML();

                // Convert UploadUserFile to File objects
                const files: File[] = this.attachments
                    .filter(f => f.raw)
                    .map(f => f.raw as File);

                if (this.replyToMessage) {
                    await new MessagesController().reply(this.replyToMessage?.id, this.from, this.to, this.cc, this.bcc, this.deliverToAll, this.subject, body, files);
                } else {
                    await new MessagesController().send(this.from, this.to, this.cc, this.bcc, this.deliverToAll, this.subject, body, files);
                }
                
                ElNotification.success({ title: "Message sent" });


                this.close();
            } catch (e: any) {
                ElNotification.error({
                    title: "Send Failed",
                    message: e.message,
                });
            } finally {
                this.sendInProgress = false;
            }
        }

        @Watch("replyToMessage")
        @Watch("replyAll")
        async onReplyToMessageChanged() {

            let body: string;

            if (this.replyToMessage) {

                this.subject = "Re: " + this.replyToMessage.subject;
                this.from = this.replyToMessage.deliveredTo[0];
                this.fromChoices = this.replyToMessage.deliveredTo;

                if (this.replyAll) {
                    this.cc = this.replyToMessage.cc.join(", ");
                    this.to = replyToAddresses(this.replyToMessage.headers, this.replyToMessage.from, this.replyToMessage.to, true);
                } else {
                    this.cc = "";
                    this.to = replyToAddresses(this.replyToMessage.headers, this.replyToMessage.from, this.replyToMessage.to, false);
                }

                this.bcc = "";


                let messageHtml: string;

                if (this.replyToMessage.hasHtmlBody) {
                    // Etap 10c: cytowany HTML zawsze sanitizowany przez serwer (edytor działa w originie aplikacji).
                    messageHtml = (await new MessagesController().getMessageHtmlForDisplay(this.replyToMessage.id, true)).html;
                } else {
                    const text = await new MessagesController().getMessagePlainText(this.replyToMessage.id);

                    const textArea = document.createElement("textarea");
                    textArea.innerText = text;
                    messageHtml = textArea.innerHTML.split("<br>").join("\n");
                }

                body = replyBodyHtml(this.replyToMessage.receivedDate, this.replyToMessage.from, messageHtml);

            } else {
                this.subject =""
                this.from = "";
                this.fromChoices=[];
                this.to="";
                this.cc="";
                this.bcc="";
                body = "";
            }

            // Clear attachments when replying/composing new message
            this.attachments = [];

            (this.$refs.editor as any).setHTML('');
            (this.$refs.editor as any).pasteHTML(body, 'silent');
        }

    }




    export default toNative(MessageCompose);
</script>