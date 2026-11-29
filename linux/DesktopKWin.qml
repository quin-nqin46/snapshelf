import QtQuick
import Quickshell.Io

// 只在收到界面请求时查询。每个调用有自己的计时器，超时和进程退出只回调一次。
Item {
    id: kwin

    function queryOutput(callback) {
        var job = outputJob.createObject(kwin, { completed: callback });
        if (job) job.start();
        else callback("");
    }

    Component {
        id: outputJob

        Process {
            id: job
            property var completed

            command: ["gdbus", "call", "--session", "--dest", "org.kde.KWin",
                      "--object-path", "/KWin", "--method", "org.kde.KWin.activeOutputName"]
            stdout: StdioCollector { id: output }

            property Timer deadline: Timer {
                interval: 500
                onTriggered: job.finish("")
            }

            function start() {
                deadline.start();
                running = true;
            }

            function finish(name) {
                if (!completed) return;
                var callback = completed;
                completed = null;
                deadline.stop();
                running = false;
                destroy();
                callback(name);
            }

            onExited: (code, status) => {
                var match = code === 0 && status === 0 ? /^\('([^']+)',\)$/.exec(output.text.trim()) : null;
                finish(match ? match[1] : "");
            }
        }
    }
}
