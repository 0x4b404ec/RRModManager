import { createApp } from 'vue'
import App from './App.vue'
import './style.css'

const app = createApp(App)

// 渲染/生命周期异常不能只进控制台：宿主自检靠这个把首屏错误写进日志。
app.config.errorHandler = (error) => {
  window.__rrmError = error instanceof Error ? error.message : String(error)
  document.body.innerText = 'BOOT ERROR: ' + window.__rrmError
}

app.mount('#app')
