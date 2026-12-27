<template>
  <div style="display: flex; align-items: stretch; column-gap: 12px;">

    <el-pagination style="flex: 1 1 auto" background layout="prev, pager, next" :page-size="pageSize"
      :page-count="pageCount" :pager-count="5" :current-page="page" v-on:current-change="onCurrentPageChange"
      v-on:size-change="onPageSizeChange" :total="totalItems">
    </el-pagination>
    <div style="flex: 0 0 content; align-self: center;">Page size:</div>


    <el-input style="flex: 0 0 85px;" placeholder="Page size" v-model.number="pageSize" min="1" max="1000" type="number" @change="onPageSizeChange"
      size="small"></el-input>
  </div>
</template>

<script lang="ts">
import { Component, Vue, Emit, Prop, Watch, toNative } from "vue-facing-decorator";

import PagedResult from "@/ApiClient/PagedResult";
import ClientSettingsManager, { clampPageSize } from "@/ApiClient/ClientSettingsManager";


@Component({})
class MessageListPager extends Vue {

  page: number = 1;
  pageSize: number = 25;
  pageCount: number = 1;
  totalItems: number = 1;

  @Prop({})
  readonly pagedData: PagedResult<any> | undefined;

  async created() {
    await this.initPageSizeProps();
    this.setupSettingsListener();
  }

  private setupSettingsListener() {
    ClientSettingsManager.onSettingsChanged((oldSettings, newSettings) => {
      if (this.pageSize !== newSettings.pageSize) {
        this.pageSize = newSettings.pageSize;
        this.onPageSizeChange(this.pageSize);
      }
    });
  }

  @Watch("pagedData")
  async onPagedDataChange(value: PagedResult<any> | null) {
    if (value) {
      await this.updatePagination(value);
    }
  }

  @Emit()
  onCurrentPageChange(page: number) {
    this.page = page;
    return page;
  }

  @Emit()
  onPageSizeChange(pageSize: number) {
    this.pageSize = clampPageSize(pageSize);
    // Save the page size to local storage
    ClientSettingsManager.updateClientSettings({ pageSize: this.pageSize });
    return this.pageSize;
  }

  private async initPageSizeProps() {
    const defaultPageSize = 30;
    let client = await ClientSettingsManager.getClientSettings();
    this.pageSize = client.pageSize || defaultPageSize;
  }

  updatePagination<Type>(pagedData: PagedResult<Type>): void {
    this.pageCount = pagedData.pageCount;
    this.totalItems = pagedData.rowCount;

    // Follow the page that the list shows (a search goes back to page 1), but not beyond the last page.
    // An empty list has 0 pages and must stay on page 1: with page 0 the first click on "next" did nothing.
    this.page = Math.max(1, Math.min(pagedData.currentPage, this.pageCount));
  }
    }
    export default toNative(MessageListPager)
</script>
