import axios from "axios";
import { PublicBranding } from "@/branding";

export interface BrandingView extends PublicBranding {
    defaultProductName: string;
    hasLogo: boolean;
    canEdit: boolean;
    maxLogoBytes: number;
}

/** Klient api/branding (publiczny odczyt) i api/admin/branding (zmiany, tylko administrator, ADR-069). */
export default class BrandingController {
    public async getPublic(): Promise<PublicBranding> {
        return (await axios.get("api/branding")).data as PublicBranding;
    }

    public async get(): Promise<BrandingView> {
        return (await axios.get("api/admin/branding")).data as BrandingView;
    }

    public async setName(instanceName: string): Promise<BrandingView> {
        return (await axios.put("api/admin/branding/name", { instanceName })).data as BrandingView;
    }

    public async uploadLogo(file: File): Promise<BrandingView> {
        const form = new FormData();
        form.append("file", file, file.name);
        return (await axios.post("api/admin/branding/logo", form)).data as BrandingView;
    }

    public async removeLogo(): Promise<BrandingView> {
        return (await axios.delete("api/admin/branding/logo")).data as BrandingView;
    }

    public async reset(): Promise<BrandingView> {
        return (await axios.delete("api/admin/branding")).data as BrandingView;
    }
}
