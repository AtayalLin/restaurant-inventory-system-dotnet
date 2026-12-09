<script setup lang="ts">
// 首頁依身分不同：店員是快速動作、店長是今日數字與待辦、老闆是總部儀表板
import { useSession } from '@/stores/session'
import StaffHome from './home/StaffHome.vue'
import ManagerHome from './home/ManagerHome.vue'
import OwnerHome from './home/OwnerHome.vue'

const session = useSession()
</script>

<template>
  <StaffHome v-if="session.me?.role === 'Staff'" />
  <ManagerHome v-else-if="session.me?.role === 'Manager'" />
  <OwnerHome v-else />
</template>
