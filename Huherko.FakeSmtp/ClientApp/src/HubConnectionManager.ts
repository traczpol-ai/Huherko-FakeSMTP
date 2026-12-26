import { HubConnection, HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { reactive } from 'vue';
import Server from './ApiClient/Server';
import ServerController from './ApiClient/ServerController';

export default class HubConnectionManager {

    private _connection: HubConnection;
    connected: boolean = false;
    private connectedCallbacks: (() => void)[] = [];
    started: boolean = false;
    error: Error | null = null;

    constructor(url: string) {
        this._connection = new HubConnectionBuilder().withUrl(url, { logMessageContent: true }).configureLogging(LogLevel.Trace).build();
        // S11-019: the state must change on the reactive object, otherwise the panel never shows that live updates stopped.
        this._connection.onclose(this.onConnectionClosed.bind(reactive(this)));
        this._connection.onreconnected(() => {
            for (const connectedCallback of this.connectedCallbacks) {
                connectedCallback();
            }
        });
        this._connection.on("serverchanged", this.fireServerChanged.bind(this));
    }

    async addOnConnectedCallback(connectedCallback: () => void) {

        this.connectedCallbacks.push(connectedCallback);

        if (this.connected) {
            connectedCallback();
        }
    }

    async start() {

        if (this.started) {
            return;
        }

        this.error = null;
        this.started = true;
        try {
            await this._connection.start();
            this.connected = true;

            this.fireServerChanged();
            for (const connectedCallback of this.connectedCallbacks) {
                connectedCallback();
            }
    
        } catch (e: any) {
            this.error = e;
        }
    }

    async stop() {
        this.started = false;
        await this._connection.stop();
    }

    onConnectionClosed(e: Error | undefined) {
        this.connected = false;
        this.started = false;
        this.error = e || null;
    }


    on(eventName: string, handler: (...args: any[]) => void) {
        this._connection.on(eventName, handler);
    }

    off(eventName: string, handler: (...args: any[]) => void) {
        this._connection.off(eventName, handler);
    }

    fireServerChanged(...args: any[]) {
        this.serverPromise = null;

        for (let handler of this.onServerChangedHandlers) {
            handler.call(this);
        }
    }

    onServerChanged(handler: (...args: any[]) => void) {
        this.onServerChangedHandlers.push(handler);
    }

    removeServerChangedHandler(handler: (...args: any[]) => void) {
        const index = this.onServerChangedHandlers.indexOf(handler);
        if (index > -1) {
            this.onServerChangedHandlers.splice(index, 1);
        }
    }

    private onServerChangedHandlers: ((...args: any[]) => void)[] = []

    async getServer() {
        if (!this.serverPromise) {
            const promise = new ServerController().getServer();
            this.serverPromise = promise;
            // A failed request must not be kept: the Settings dialog showed its error until the page was reloaded.
            promise.catch(() => {
                if (this.serverPromise === promise) this.serverPromise = null;
            });
        }

        return this.serverPromise;
    }

    serverPromise: Promise<Server> | null = null;



}

